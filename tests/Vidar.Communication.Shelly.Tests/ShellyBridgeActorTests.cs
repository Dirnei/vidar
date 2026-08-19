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
        bridge.Tell(new RegisterDeviceForPolling(deviceId, "shelly", nativeId, "10.0.0.5", 2,
            [new CapabilityDescriptor { Key = "light", Label = "Light", Unit = UnitType.OnOff, Commandable = true }]));

        bridge.Tell(new DeviceCommand(deviceId, "shelly", nativeId, "light", true));

        AwaitAssert(
            () => Assert.Contains(handler.Snapshot(), r => r.Contains("/rpc/Light.Set") && r.Contains("on=true")),
            TimeSpan.FromSeconds(5),
            TimeSpan.FromMilliseconds(100));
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
        bridge.Tell(new RegisterDeviceForPolling(deviceId, "shelly", nativeId, "10.0.0.9", 2,
            [new CapabilityDescriptor { Key = "cover", Label = "Cover", Unit = UnitType.Percent, Commandable = true, Min = 0, Max = 100 }]));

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
        bridge.Tell(new RegisterDeviceForPolling(deviceId, "shelly", nativeId, host, 2,
            [new CapabilityDescriptor { Key = "switch", Label = "Switch", Unit = UnitType.OnOff, Commandable = true }]));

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
        bridge.Tell(new RegisterDeviceForPolling(deviceId, "shelly", nativeId, "10.0.0.43", 2,
            [new CapabilityDescriptor { Key = "switch", Label = "Switch", Unit = UnitType.OnOff, Commandable = true }]));

        bridge.Tell(new DeviceCommand(deviceId, "shelly", nativeId, "switch", true));
        var unhealthy = shardProxy.ExpectMsg<DeviceUnhealthy>(TimeSpan.FromSeconds(5));
        Assert.Equal(deviceId, unhealthy.DeviceId);

        handler.Recover();
        bridge.Tell(new DeviceCommand(deviceId, "shelly", nativeId, "switch", true));
        var healthy = shardProxy.ExpectMsg<DeviceHealthy>(TimeSpan.FromSeconds(5));
        Assert.Equal(deviceId, healthy.DeviceId);
    }
}
