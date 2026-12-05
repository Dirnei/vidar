using System.Net;
using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Configuration;
using Akka.Hosting;
using Akka.TestKit.Xunit2;
using Vidar.Core.Capabilities;
using Vidar.Core.Messages;
using Vidar.Core.Plugins;
using Vidar.Core.Sharding;
using Vidar.Core.Wire;

namespace Vidar.Communication.Shelly.Tests;

public sealed class ShellyBridgeActorTests : TestKit
{
    private static readonly Config TestConfig = ConfigurationFactory.ParseString(@"
        akka {
            actor.provider = cluster
            remote.dot-netty.tcp {
                hostname = ""127.0.0.1""
                port = 0
            }
            cluster {
                seed-nodes = [""akka.tcp://test@127.0.0.1:2552""]
                auto-down-unreachable-after = 5s
            }
        }
    ").WithFallback(DistributedPubSub.DefaultConfig());

    public ShellyBridgeActorTests() : base(TestConfig, "ShellyBridgeActorTests") { }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly List<string> _requests = [];

        public string[] Snapshot()
        {
            lock (_requests) return [.. _requests];
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (_requests) _requests.Add(request.RequestUri!.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
        }
    }

    // Fails every request until told to recover, so tests can drive an unhealthy->healthy edge.
    private sealed class FlakyHandler : HttpMessageHandler
    {
        private volatile bool _healthy;

        public void Recover() => _healthy = true;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(_healthy
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") }
                : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
    }

    // Answers like a Shelly: a canned JSON body per URL path; any other path is a 404.
    private sealed class StubShellyHandler(Dictionary<string, string> bodiesByPath) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(bodiesByPath.TryGetValue(request.RequestUri!.AbsolutePath, out var body)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    private sealed class UnreachableHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("No route to host"));
    }

    private static readonly Dictionary<string, string> Gen2Switch = new()
    {
        ["/shelly"] = """{"gen":2,"mac":"A8032ABCDEF0","model":"SNSW-001P16EU"}""",
        ["/rpc/Shelly.GetStatus"] = """{"switch:0":{"output":true,"apower":1.5}}""",
        ["/rpc/Shelly.GetDeviceInfo"] = """{"name":"Kitchen Plug"}""",
    };

    private IActorRef CreateBridge(HttpMessageHandler handler)
    {
        var registry = ActorRegistry.For(Sys);
        registry.Register<PluginRegistry>(CreateTestProbe());
        registry.Register<DeviceTwinRegion>(CreateTestProbe());
        return Sys.ActorOf(ShellyBridgeActor.Props(new ShellyHttpClient(new HttpClient(handler))));
    }

    private Akka.TestKit.TestProbe SubscribeToDiscovered()
    {
        var probe = CreateTestProbe();
        DistributedPubSub.Get(Sys).Mediator.Tell(new Subscribe("device-discovered", probe), probe);
        probe.ExpectMsg<SubscribeAck>();
        return probe;
    }

    private static InvokePluginAction AddDevice(string host) =>
        new("add-device", new Dictionary<string, string> { ["host"] = host });

    [Fact]
    public void Manifest_DeclaresAddDeviceActionWithRequiredHost_AndNoSettings()
    {
        var manifest = ShellyBridgeActor.ManifestDefinition;

        Assert.Equal("Shelly", manifest.DisplayName);
        Assert.Empty(manifest.Settings);
        var action = Assert.Single(manifest.Actions);
        Assert.Equal("add-device", action.Id);
        Assert.Equal(PluginActionKind.AddDevice, action.Kind);
        var host = Assert.Single(action.Inputs);
        Assert.Equal("host", host.Key);
        Assert.True(host.Required);
    }

    // The device page offers exactly the per-device settings a plugin declares; changing one
    // re-registers the device, and this bridge takes the new address from the registration.
    [Fact]
    public void Manifest_DeclaresHostAsDeviceSetting()
    {
        var host = Assert.Single(ShellyBridgeActor.ManifestDefinition.DeviceSettings!);
        Assert.Equal("host", host.Key);
        Assert.Equal(PluginFieldType.Text, host.Type);
        Assert.False(host.IsSecret);
    }

    [Fact]
    public void AddDevice_Reachable_DiscoversDeviceAndRepliesOk()
    {
        var discovered = SubscribeToDiscovered();
        var bridge = CreateBridge(new StubShellyHandler(Gen2Switch));

        bridge.Tell(AddDevice("10.0.0.7"), TestActor);

        var result = ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5));
        Assert.Equal(PluginActionOutcome.Ok, result.Outcome);
        Assert.Contains("10.0.0.7", result.Message);

        var device = discovered.ExpectMsg<DeviceDiscovered>(TimeSpan.FromSeconds(5));
        Assert.Equal("shelly", device.CommunicationType);
        Assert.Equal("A8032ABCDEF0", device.NativeId);
        Assert.Equal(new[] { "switch", "power", "energy" }, device.Capabilities.Select(c => c.Key));
        Assert.Equal("10.0.0.7", device.Metadata["host"]);
        Assert.Equal("2", device.Metadata["generation"]);
        Assert.Equal("Kitchen Plug", device.Metadata["name"]);
    }

    [Fact]
    public void AddDevice_DualCover_DiscoversOneDevicePerChannel()
    {
        var discovered = SubscribeToDiscovered();
        var bridge = CreateBridge(new StubShellyHandler(new Dictionary<string, string>
        {
            ["/shelly"] = """{"gen":2,"mac":"2CBCBBB0F278"}""",
            ["/rpc/Shelly.GetStatus"] = """{"cover:0":{"apower":0},"cover:1":{"apower":0}}""",
        }));

        bridge.Tell(AddDevice("10.0.0.9"), TestActor);

        Assert.Equal(PluginActionOutcome.Ok, ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5)).Outcome);
        var ids = new[]
        {
            discovered.ExpectMsg<DeviceDiscovered>(TimeSpan.FromSeconds(5)).NativeId,
            discovered.ExpectMsg<DeviceDiscovered>(TimeSpan.FromSeconds(5)).NativeId,
        };
        Assert.Equal(new[] { "2CBCBBB0F278-0", "2CBCBBB0F278-1" }, ids);
    }

    [Fact]
    public void AddDevice_Gen1_UsesStatusAndSettingsEndpoints()
    {
        var discovered = SubscribeToDiscovered();
        var bridge = CreateBridge(new StubShellyHandler(new Dictionary<string, string>
        {
            ["/shelly"] = """{"type":"SHSW-1","mac":"AABBCCDDEEFF","num_outputs":1}""",
            ["/status"] = """{"relays":[{"ison":false}],"tmp":{"tC":30}}""",
            ["/settings"] = """{"name":"Hall Relay"}""",
        }));

        bridge.Tell(AddDevice("10.0.0.8"), TestActor);

        Assert.Equal(PluginActionOutcome.Ok, ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5)).Outcome);
        var device = discovered.ExpectMsg<DeviceDiscovered>(TimeSpan.FromSeconds(5));
        Assert.Equal(new[] { "switch", "power", "energy", "temperature" }, device.Capabilities.Select(c => c.Key));
        Assert.Equal("1", device.Metadata["generation"]);
        Assert.Equal("Hall Relay", device.Metadata["name"]);
    }

    [Fact]
    public void AddDevice_Unreachable_RepliesErrorAndDiscoversNothing()
    {
        var discovered = SubscribeToDiscovered();
        var bridge = CreateBridge(new UnreachableHandler());

        bridge.Tell(AddDevice("10.0.0.250"), TestActor);

        var result = ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5));
        Assert.Equal(PluginActionOutcome.Error, result.Outcome);
        Assert.Contains("Cannot reach device at 10.0.0.250", result.Message);
        discovered.ExpectNoMsg(TimeSpan.FromMilliseconds(300));
    }

    [Fact]
    public void AddDevice_AlreadyConfigured_RepliesOkWithThatMessage_AndDoesNotRediscover()
    {
        var discovered = SubscribeToDiscovered();
        var bridge = CreateBridge(new StubShellyHandler(Gen2Switch));
        bridge.Tell(new RegisterDeviceForPolling(Guid.NewGuid(), "shelly", "A8032ABCDEF0",
            [new CapabilityDescriptor { Key = "switch", Label = "Switch", Unit = UnitType.OnOff, Commandable = true }],
            new Dictionary<string, string> { ["host"] = "10.0.0.7", ["generation"] = "2" }));

        bridge.Tell(AddDevice("10.0.0.7"), TestActor);

        var result = ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5));
        Assert.Equal(PluginActionOutcome.Ok, result.Outcome);
        Assert.Contains("already configured", result.Message);
        discovered.ExpectNoMsg(TimeSpan.FromMilliseconds(300));
    }

    [Fact]
    public void UnknownAction_RepliesError()
    {
        var bridge = CreateBridge(new StubShellyHandler(Gen2Switch));

        bridge.Tell(new InvokePluginAction("nope", new Dictionary<string, string>()), TestActor);

        Assert.Equal(PluginActionOutcome.Error, ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5)).Outcome);
    }

    // Regression: a device configured at runtime (RegisterDeviceForPolling arriving after the
    // bridge started) must become commandable without a restart. Previously the Shelly bridge
    // only registered the startup batch (OnPluginRegistered) and dropped runtime registrations.
    [Fact]
    public void Command_ForDeviceRegisteredAtRuntime_ReachesDevice()
    {
        var registry = ActorRegistry.For(Sys);
        registry.Register<PluginRegistry>(CreateTestProbe());
        registry.Register<DeviceTwinRegion>(CreateTestProbe());

        var handler = new RecordingHandler();
        var httpClient = new ShellyHttpClient(new HttpClient(handler));
        var bridge = Sys.ActorOf(ShellyBridgeActor.Props(httpClient));

        var deviceId = Guid.NewGuid();
        const string nativeId = "AABBCCDDEEFF";
        bridge.Tell(new RegisterDeviceForPolling(deviceId, "shelly", nativeId,
            [new CapabilityDescriptor { Key = "light", Label = "Light", Unit = UnitType.OnOff, Commandable = true }],
            new Dictionary<string, string> { ["host"] = "10.0.0.5", ["generation"] = "2" }));

        bridge.Tell(new DeviceCommand(deviceId, "shelly", nativeId, "light", true));

        AwaitAssert(
            () => Assert.Contains(handler.Snapshot(), r => r.Contains("/rpc/Light.Set") && r.Contains("on=true")),
            TimeSpan.FromSeconds(5),
            TimeSpan.FromMilliseconds(100));
    }

    private (RecordingHandler Handler, IActorRef Bridge, Guid DeviceId, string NativeId) LightBridge(int generation)
    {
        var registry = ActorRegistry.For(Sys);
        registry.Register<PluginRegistry>(CreateTestProbe());
        registry.Register<DeviceTwinRegion>(CreateTestProbe());

        var handler = new RecordingHandler();
        var bridge = Sys.ActorOf(ShellyBridgeActor.Props(new ShellyHttpClient(new HttpClient(handler))));

        var deviceId = Guid.NewGuid();
        var nativeId = $"LIGHT{generation}{Guid.NewGuid():N}"[..12];
        bridge.Tell(new RegisterDeviceForPolling(deviceId, "shelly", nativeId,
            [new CapabilityDescriptor { Key = "light", Label = "Light", Unit = UnitType.OnOff, Commandable = true }],
            new Dictionary<string, string> { ["host"] = "10.0.0.7", ["generation"] = generation.ToString() }));
        return (handler, bridge, deviceId, nativeId);
    }

    private void AwaitRequest(RecordingHandler handler, Func<string, bool> match) =>
        AwaitAssert(() => Assert.Contains(handler.Snapshot(), r => match(r)),
            TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(100));

    // The API sends light commands as an object of fields.
    [Fact]
    public void LightCommand_WithOnField_SwitchesTheLight()
    {
        var (handler, bridge, deviceId, nativeId) = LightBridge(2);

        bridge.Tell(new DeviceCommand(deviceId, "shelly", nativeId, "light",
            CapabilityValue.From(new Dictionary<string, object> { ["on"] = false })));

        AwaitRequest(handler, r => r.Contains("/rpc/Light.Set") && r.Contains("on=false") && !r.Contains("brightness"));
    }

    [Fact]
    public void LightCommand_WithBrightnessField_DimsAndSwitchesOn()
    {
        var (handler, bridge, deviceId, nativeId) = LightBridge(2);

        // Numbers arrive as doubles from the API.
        bridge.Tell(new DeviceCommand(deviceId, "shelly", nativeId, "light",
            CapabilityValue.From(new Dictionary<string, object> { ["brightness"] = 40d })));

        AwaitRequest(handler, r => r.Contains("/rpc/Light.Set") && r.Contains("on=true") && r.Contains("brightness=40"));
    }

    [Fact]
    public void LightCommand_WithBothFields_SendsBoth()
    {
        var (handler, bridge, deviceId, nativeId) = LightBridge(2);

        bridge.Tell(new DeviceCommand(deviceId, "shelly", nativeId, "light",
            CapabilityValue.From(new Dictionary<string, object> { ["on"] = false, ["brightness"] = 25d })));

        AwaitRequest(handler, r => r.Contains("/rpc/Light.Set") && r.Contains("on=false") && r.Contains("brightness=25"));
    }

    [Fact]
    public void LightCommand_WithFields_OnGen1_UsesTheRestApi()
    {
        var (handler, bridge, deviceId, nativeId) = LightBridge(1);

        bridge.Tell(new DeviceCommand(deviceId, "shelly", nativeId, "light",
            CapabilityValue.From(new Dictionary<string, object> { ["brightness"] = 60d })));

        AwaitRequest(handler, r => r.Contains("/light/0") && r.Contains("turn=on") && r.Contains("brightness=60"));
    }

    // A dual-cover channel is addressed via a "MAC-<channel>" nativeId; the bridge must route the
    // command to that channel's cover component, not the hardcoded cover:0.
    [Fact]
    public void CoverCommand_ForChannelOne_RoutesToCoverOne()
    {
        var registry = ActorRegistry.For(Sys);
        registry.Register<PluginRegistry>(CreateTestProbe());
        registry.Register<DeviceTwinRegion>(CreateTestProbe());

        var handler = new RecordingHandler();
        var httpClient = new ShellyHttpClient(new HttpClient(handler));
        var bridge = Sys.ActorOf(ShellyBridgeActor.Props(httpClient));

        var deviceId = Guid.NewGuid();
        const string nativeId = "2CBCBBB0F278-1";
        bridge.Tell(new RegisterDeviceForPolling(deviceId, "shelly", nativeId,
            [new CapabilityDescriptor { Key = "cover", Label = "Cover", Unit = UnitType.Percent, Commandable = true, Min = 0, Max = 100 }],
            new Dictionary<string, string> { ["host"] = "10.0.0.9", ["generation"] = "2" }));

        bridge.Tell(new DeviceCommand(deviceId, "shelly", nativeId, "cover", 50));

        AwaitAssert(
            () => Assert.Contains(handler.Snapshot(), r => r.Contains("/rpc/Cover.GoToPosition") && r.Contains("id=1") && r.Contains("pos=50")),
            TimeSpan.FromSeconds(5),
            TimeSpan.FromMilliseconds(100));
    }

    // Per-device HTTP reachability: a command that fails to reach the device must be reported
    // unhealthy with a concrete reason (not silently swallowed, not a plugin-wide status flip).
    [Fact]
    public void Command_WhenDeviceUnreachable_ReportsDeviceUnhealthy()
    {
        var registry = ActorRegistry.For(Sys);
        registry.Register<PluginRegistry>(CreateTestProbe());
        var shardProxy = CreateTestProbe();
        registry.Register<DeviceTwinRegion>(shardProxy);

        var handler = new FlakyHandler();
        var httpClient = new ShellyHttpClient(new HttpClient(handler));
        var bridge = Sys.ActorOf(ShellyBridgeActor.Props(httpClient));

        var deviceId = Guid.NewGuid();
        const string nativeId = "AABBCCDDEE01";
        const string host = "10.0.0.42";
        bridge.Tell(new RegisterDeviceForPolling(deviceId, "shelly", nativeId,
            [new CapabilityDescriptor { Key = "switch", Label = "Switch", Unit = UnitType.OnOff, Commandable = true }],
            new Dictionary<string, string> { ["host"] = host, ["generation"] = "2" }));

        bridge.Tell(new DeviceCommand(deviceId, "shelly", nativeId, "switch", true));

        var unhealthy = shardProxy.ExpectMsg<DeviceUnhealthy>(TimeSpan.FromSeconds(5));
        Assert.Equal(deviceId, unhealthy.DeviceId);
        Assert.Contains(host, unhealthy.Reason);
    }

    // Edge-triggered recovery: once a device's failure episode was reported, the next successful
    // command must report it healthy again exactly once.
    [Fact]
    public void Command_AfterFailureThenSuccess_ReportsDeviceHealthy()
    {
        var registry = ActorRegistry.For(Sys);
        registry.Register<PluginRegistry>(CreateTestProbe());
        var shardProxy = CreateTestProbe();
        registry.Register<DeviceTwinRegion>(shardProxy);

        var handler = new FlakyHandler();
        var httpClient = new ShellyHttpClient(new HttpClient(handler));
        var bridge = Sys.ActorOf(ShellyBridgeActor.Props(httpClient));

        var deviceId = Guid.NewGuid();
        const string nativeId = "AABBCCDDEE02";
        bridge.Tell(new RegisterDeviceForPolling(deviceId, "shelly", nativeId,
            [new CapabilityDescriptor { Key = "switch", Label = "Switch", Unit = UnitType.OnOff, Commandable = true }],
            new Dictionary<string, string> { ["host"] = "10.0.0.43", ["generation"] = "2" }));

        bridge.Tell(new DeviceCommand(deviceId, "shelly", nativeId, "switch", true));
        var unhealthy = shardProxy.ExpectMsg<DeviceUnhealthy>(TimeSpan.FromSeconds(5));
        Assert.Equal(deviceId, unhealthy.DeviceId);

        handler.Recover();
        bridge.Tell(new DeviceCommand(deviceId, "shelly", nativeId, "switch", true));
        var healthy = shardProxy.ExpectMsg<DeviceHealthy>(TimeSpan.FromSeconds(5));
        Assert.Equal(deviceId, healthy.DeviceId);
    }

    // ── Address and generation come from the device's settings ──────────────
    // The registration no longer has Host / Generation fields; the host hands over the device's
    // stored settings, where discovery put both (see ShellyProbe metadata: "host", "generation").

    private (IActorRef Bridge, RecordingHandler Handler) CreateRecordingBridge()
    {
        var registry = ActorRegistry.For(Sys);
        registry.Register<PluginRegistry>(CreateTestProbe());
        registry.Register<DeviceTwinRegion>(CreateTestProbe());
        var handler = new RecordingHandler();
        return (Sys.ActorOf(ShellyBridgeActor.Props(new ShellyHttpClient(new HttpClient(handler)))), handler);
    }

    private static readonly List<CapabilityDescriptor> SwitchCaps =
        [new CapabilityDescriptor { Key = "switch", Label = "Switch", Unit = UnitType.OnOff, Commandable = true }];

    [Fact]
    public void Registration_Gen1FromSettings_UsesTheGen1Api()
    {
        var (bridge, handler) = CreateRecordingBridge();
        var deviceId = Guid.NewGuid();
        bridge.Tell(new RegisterDeviceForPolling(deviceId, "shelly", "GEN1DEVICE", SwitchCaps,
            new Dictionary<string, string> { ["host"] = "10.0.0.21", ["generation"] = "1" }));

        bridge.Tell(new DeviceCommand(deviceId, "shelly", "GEN1DEVICE", "switch", true));

        AwaitAssert(
            () => Assert.Contains(handler.Snapshot(), r => r == "http://10.0.0.21/relay/0?turn=on"),
            TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(100));
    }

    // A device stored without a generation is Gen2+, as before (the host used to pass 0).
    [Fact]
    public void Registration_WithoutGeneration_UsesTheGen2Api()
    {
        var (bridge, handler) = CreateRecordingBridge();
        var deviceId = Guid.NewGuid();
        bridge.Tell(new RegisterDeviceForPolling(deviceId, "shelly", "NOGEN", SwitchCaps,
            new Dictionary<string, string> { ["host"] = "10.0.0.22" }));

        bridge.Tell(new DeviceCommand(deviceId, "shelly", "NOGEN", "switch", true));

        AwaitAssert(
            () => Assert.Contains(handler.Snapshot(), r => r.StartsWith("http://10.0.0.22/rpc/Switch.Set")),
            TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(100));
    }

    // Changing the declared "host" device setting makes the host send the registration again;
    // the bridge must talk to the new address from then on.
    [Fact]
    public void ReRegistration_WithNewHost_SwitchesToTheNewAddress()
    {
        var (bridge, handler) = CreateRecordingBridge();
        var deviceId = Guid.NewGuid();
        bridge.Tell(new RegisterDeviceForPolling(deviceId, "shelly", "MOVED", SwitchCaps,
            new Dictionary<string, string> { ["host"] = "10.0.0.30", ["generation"] = "2" }));
        bridge.Tell(new RegisterDeviceForPolling(deviceId, "shelly", "MOVED", SwitchCaps,
            new Dictionary<string, string> { ["host"] = "10.0.0.31", ["generation"] = "2" }));

        bridge.Tell(new DeviceCommand(deviceId, "shelly", "MOVED", "switch", true));

        AwaitAssert(
            () => Assert.Contains(handler.Snapshot(), r => r.StartsWith("http://10.0.0.31/rpc/Switch.Set")),
            TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(100));
        Assert.DoesNotContain(handler.Snapshot(), r => r.Contains("10.0.0.30"));
    }

    // What discovery puts into the metadata is what ends up in the stored settings on accept, so
    // these two keys must be there for the registration above to work.
    [Fact]
    public void AddDevice_DiscoveredMetadata_CarriesHostAndGeneration()
    {
        var discovered = SubscribeToDiscovered();
        var bridge = CreateBridge(new StubShellyHandler(Gen2Switch));

        bridge.Tell(AddDevice("10.0.0.7"), TestActor);
        ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5));

        var device = discovered.ExpectMsg<DeviceDiscovered>(TimeSpan.FromSeconds(5));
        Assert.Equal("10.0.0.7", device.Metadata["host"]);
        Assert.Equal("2", device.Metadata["generation"]);
    }
}
