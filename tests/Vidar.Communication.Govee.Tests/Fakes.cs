using System.Net;

namespace Vidar.Communication.Govee.Tests;

// Lamps on a pretend network: each has an address, an id and a state that local commands change,
// as the real lamp's state follows turn / brightness / colorwc.
public sealed class FakeLan : IGoveeLan
{
    public sealed class LampState(string device, string sku)
    {
        public string Device { get; } = device;
        public string Sku { get; } = sku;
        public GoveeLanStatus Status { get; set; } = new(true, 21, 255, 178, 54, 0);
        /// <summary>The lamp neither answers nor obeys.</summary>
        public bool Silent { get; set; }
        /// <summary>The lamp answers but ignores commands.</summary>
        public bool IgnoresCommands { get; set; }
    }

    private readonly object _lock = new();
    private readonly Dictionary<string, LampState> _lamps = new();
    private readonly List<(string Host, string Message)> _sent = new();
    private int _statusQuestions;
    private int _sweeps;

    public string? BindError { get; set; }

    public LampState Add(string host, string device, string sku = "H60B0")
    {
        lock (_lock) return _lamps[host] = new LampState(device, sku);
    }

    public void Move(string from, string to)
    {
        lock (_lock)
        {
            _lamps[to] = _lamps[from];
            _lamps.Remove(from);
        }
    }

    public IReadOnlyList<(string Host, string Message)> Sent
    {
        get { lock (_lock) return _sent.ToList(); }
    }

    public int StatusQuestions
    {
        get { lock (_lock) return _statusQuestions; }
    }

    public int Sweeps
    {
        get { lock (_lock) return _sweeps; }
    }

    private GoveeScanAnswer? Scan(string host)
    {
        lock (_lock)
            return _lamps.TryGetValue(host, out var lamp) && !lamp.Silent
                ? new GoveeScanAnswer(host, lamp.Device, lamp.Sku, "1.06.24")
                : null;
    }

    public Task<GoveeScanAnswer?> ScanAsync(string host, TimeSpan timeout, CancellationToken ct = default) =>
        Task.FromResult(BindError is null ? Scan(host) : null);

    public Task<IReadOnlyList<GoveeScanAnswer>> SweepAsync(IReadOnlyList<IPAddress> addresses, CancellationToken ct = default)
    {
        lock (_lock) _sweeps++;
        IReadOnlyList<GoveeScanAnswer> found = BindError is not null
            ? Array.Empty<GoveeScanAnswer>()
            : addresses.Select(a => Scan(a.ToString())).OfType<GoveeScanAnswer>().ToList();
        return Task.FromResult(found);
    }

    public Task<GoveeLanStatus?> StatusAsync(string host, CancellationToken ct = default)
    {
        lock (_lock)
        {
            _statusQuestions++;
            return Task.FromResult(BindError is null && _lamps.TryGetValue(host, out var lamp) && !lamp.Silent
                ? lamp.Status
                : null);
        }
    }

    public Task<bool> SendAsync(string host, string message, CancellationToken ct = default)
    {
        lock (_lock)
        {
            _sent.Add((host, message));
            if (_lamps.TryGetValue(host, out var lamp) && !lamp.Silent && !lamp.IgnoresCommands
                && GoveeLanMessages.TryRead(message, out var cmd, out var data))
            {
                var s = lamp.Status;
                switch (cmd)
                {
                    case "turn":
                        lamp.Status = s with { On = data.GetProperty("value").GetInt32() != 0 };
                        break;
                    case "brightness":
                        lamp.Status = s with { Brightness = data.GetProperty("value").GetInt32() };
                        break;
                    case "colorwc":
                        var c = data.GetProperty("color");
                        lamp.Status = s with
                        {
                            R = c.GetProperty("r").GetInt32(), G = c.GetProperty("g").GetInt32(),
                            B = c.GetProperty("b").GetInt32(), Kelvin = data.GetProperty("colorTemInKelvin").GetInt32(),
                        };
                        break;
                }
            }
        }
        return Task.FromResult(true);
    }

    public void Dispose() { }
}

// Govee's account: a device list, a state per device and what was asked of it.
public sealed class FakeCloud : IGoveeCloud
{
    private readonly object _lock = new();
    private readonly List<(string Device, GoveeCloudCommand Command)> _controls = new();
    private readonly Dictionary<string, GoveeCloudState> _states = new();
    private int _stateRequests;
    private int _deviceRequests;
    private int _sceneRequests;

    public List<GoveeCloudDevice> Devices { get; set; } = new();
    public Dictionary<string, List<GoveeCloudOption>> Scenes { get; } = new();

    /// <summary>When set, every request fails with it.</summary>
    public GoveeCloudException? Failure { get; set; }

    /// <summary>What a command does to the device's state; the default changes nothing.</summary>
    public Func<GoveeCloudState, GoveeCloudCommand, GoveeCloudState>? OnControl { get; set; }

    public string? LastKey { get; private set; }

    public IReadOnlyList<(string Device, GoveeCloudCommand Command)> Controls
    {
        get { lock (_lock) return _controls.ToList(); }
    }

    public int StateRequests
    {
        get { lock (_lock) return _stateRequests; }
    }

    public int DeviceRequests
    {
        get { lock (_lock) return _deviceRequests; }
    }

    public int SceneRequests
    {
        get { lock (_lock) return _sceneRequests; }
    }

    public int Requests
    {
        get { lock (_lock) return _stateRequests + _deviceRequests + _sceneRequests + _controls.Count; }
    }

    public void SetState(string device, GoveeCloudState state)
    {
        lock (_lock) _states[device] = state;
    }

    public static GoveeCloudState State(bool? online = true, bool? on = true, int? brightness = 21,
        int? rgb = 16757302, int? kelvin = 0, Dictionary<string, bool>? toggles = null) =>
        new(online, on, brightness, rgb, kelvin, toggles ?? new Dictionary<string, bool>());

    public Task<IReadOnlyList<GoveeCloudDevice>> GetDevicesAsync(string apiKey, CancellationToken ct = default)
    {
        lock (_lock)
        {
            _deviceRequests++;
            LastKey = apiKey;
            return Failure is not null
                ? Task.FromException<IReadOnlyList<GoveeCloudDevice>>(Failure)
                : Task.FromResult<IReadOnlyList<GoveeCloudDevice>>(Devices.ToList());
        }
    }

    public Task<GoveeCloudState> GetStateAsync(string apiKey, string sku, string device, CancellationToken ct = default)
    {
        lock (_lock)
        {
            _stateRequests++;
            LastKey = apiKey;
            if (Failure is not null) return Task.FromException<GoveeCloudState>(Failure);
            return Task.FromResult(_states.TryGetValue(device, out var state) ? state : State());
        }
    }

    public Task ControlAsync(string apiKey, string sku, string device, GoveeCloudCommand command, CancellationToken ct = default)
    {
        lock (_lock)
        {
            _controls.Add((device, command));
            LastKey = apiKey;
            if (Failure is not null) return Task.FromException(Failure);
            if (OnControl is not null)
                _states[device] = OnControl(_states.TryGetValue(device, out var state) ? state : State(), command);
            return Task.CompletedTask;
        }
    }

    public Task<IReadOnlyList<GoveeCloudOption>> GetScenesAsync(string apiKey, string sku, string device, CancellationToken ct = default)
    {
        lock (_lock)
        {
            _sceneRequests++;
            if (Failure is not null) return Task.FromException<IReadOnlyList<GoveeCloudOption>>(Failure);
            return Task.FromResult<IReadOnlyList<GoveeCloudOption>>(
                Scenes.TryGetValue(device, out var scenes) ? scenes.ToList() : new List<GoveeCloudOption>());
        }
    }
}

public static class Recorded
{
    public const string H60B0 = "15:9F:CA:54:01:C6:5A:7E";
    public const string H6199 = "2D:98:D0:34:38:39:3F:3C";
    public const string H6076 = "2F:9A:CB:54:06:46:4C:19";

    /// <summary>The account's recorded device list (Fixtures/devices.json).</summary>
    public static List<GoveeCloudDevice> Devices() =>
        GoveeCloudClient.ParseDevices(File.ReadAllText("Fixtures/devices.json")).ToList();

    public static GoveeCloudDevice Device(string id) => Devices().Single(d => d.Device == id);

    public static List<GoveeCloudOption> ForestAndSunrise() =>
        GoveeCloudClient.ParseScenes(File.ReadAllText("Fixtures/scenes.json")).ToList();
}
