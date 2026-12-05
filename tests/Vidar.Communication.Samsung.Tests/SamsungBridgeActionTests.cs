using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Configuration;
using Akka.Hosting;
using Akka.TestKit;
using Akka.TestKit.Xunit2;
using Vidar.Core.Messages;
using Vidar.Core.Plugins;
using Vidar.Core.Sharding;

namespace Vidar.Communication.Samsung.Tests;

// The add-device action: pairing waits on a human accepting the on-TV Allow prompt, so the bridge
// answers `pending` as soon as the probe starts and publishes the TV once it is paired. The REST +
// WebSocket probe itself is replaced by a stub.
public sealed class SamsungBridgeActionTests : TestKit
{
    private static readonly Config TestConfig = ConfigurationFactory.ParseString(@"
        akka {
            actor.provider = cluster
            remote.dot-netty.tcp {
                hostname = ""127.0.0.1""
                port = 0
            }
            cluster {
                seed-nodes = [""akka.tcp://SamsungBridgeActionTests@127.0.0.1:2566""]
                auto-down-unreachable-after = 5s
            }
        }
    ").WithFallback(DistributedPubSub.DefaultConfig());

    public SamsungBridgeActionTests() : base(TestConfig, "SamsungBridgeActionTests") { }

    private IActorRef CreateBridge(Func<string, Task<SamsungBridgeActor.ProbeResult>> probe)
    {
        var registry = ActorRegistry.For(Sys);
        registry.Register<PluginRegistry>(CreateTestProbe());
        registry.Register<DeviceTwinRegion>(CreateTestProbe());
        return Sys.ActorOf(SamsungBridgeActor.Props(probe));
    }

    private TestProbe SubscribeToDiscovered()
    {
        var probe = CreateTestProbe();
        DistributedPubSub.Get(Sys).Mediator.Tell(new Subscribe("device-discovered", probe), probe);
        probe.ExpectMsg<SubscribeAck>();
        return probe;
    }

    private static InvokePluginAction AddDevice(string host) =>
        new("add-device", new Dictionary<string, string> { ["host"] = host });

    [Fact]
    public void DeviceResource_ForATvWithoutAnActor_IsUnavailable()
    {
        var bridge = CreateBridge(_ => Task.FromResult(new SamsungBridgeActor.ProbeResult("h", null, null, "unused")));

        bridge.Tell(new DeviceResourceRequest("unknown-tv", "GET", "art/pictures"), TestActor);

        Assert.Equal(503, ExpectMsg<DeviceResourceResult>().Status);
    }

    [Fact]
    public void DeviceResource_IsAnsweredByTheTvsOwnActor()
    {
        var bridge = CreateBridge(_ => Task.FromResult(new SamsungBridgeActor.ProbeResult("h", null, null, "unused")));
        bridge.Tell(new RegisterDeviceForPolling(Guid.NewGuid(), "samsung", "tv-1", new(),
            new Dictionary<string, string> { ["host"] = "no host", ["frameTv"] = "false" }));

        bridge.Tell(new DeviceResourceRequest("tv-1", "GET", "art/pictures"), TestActor);

        // The device actor's own answer for a TV that is no Frame.
        var result = ExpectMsg<DeviceResourceResult>();
        Assert.Equal(404, result.Status);
        Assert.Contains("art mode", result.Message);
    }

    [Fact]
    public void Manifest_DeclaresAddDeviceWithRequiredHost()
    {
        var manifest = SamsungBridgeActor.ManifestDefinition;

        Assert.Equal("Samsung TV", manifest.DisplayName);
        Assert.Empty(manifest.Settings);
        var action = Assert.Single(manifest.Actions);
        Assert.Equal("add-device", action.Id);
        Assert.Equal(PluginActionKind.AddDevice, action.Kind);
        var host = Assert.Single(action.Inputs);
        Assert.Equal("host", host.Key);
        Assert.True(host.Required);
        Assert.Contains("Allow", action.Description);
    }

    // The device page offers exactly the per-device settings a plugin declares; changing one
    // re-registers the device, and this bridge takes the new address from the registration.
    [Fact]
    public void Manifest_DeclaresHostAndExtraAppsAsDeviceSettings()
    {
        var settings = SamsungBridgeActor.ManifestDefinition.DeviceSettings!;
        Assert.Equal(new[] { "host", "extraApps" }, settings.Select(f => f.Key));
        var host = settings[0];
        Assert.Equal("host", host.Key);
        Assert.Equal(PluginFieldType.Text, host.Type);
        Assert.False(host.IsSecret);
    }

    [Fact]
    public void AddDevice_RepliesPendingImmediately_ThenDiscoversOncePaired()
    {
        var discovered = SubscribeToDiscovered();
        var pairing = new TaskCompletionSource<SamsungBridgeActor.ProbeResult>();
        var bridge = CreateBridge(_ => pairing.Task);

        bridge.Tell(AddDevice("192.168.1.60"), TestActor);

        // The answer arrives while the probe is still waiting for the Allow prompt.
        var result = ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5));
        Assert.Equal(PluginActionOutcome.Pending, result.Outcome);
        Assert.Contains("Allow prompt", result.Message);
        Assert.Contains("192.168.1.60", result.Message);
        discovered.ExpectNoMsg(TimeSpan.FromMilliseconds(200));

        pairing.SetResult(new SamsungBridgeActor.ProbeResult("192.168.1.60",
            new SamsungDeviceInfo("uuid:tv-1", "Living Room TV", "UE55", "AA:BB:CC:DD:EE:FF", true, true, false),
            "tok", null));

        var device = discovered.ExpectMsg<DeviceDiscovered>(TimeSpan.FromSeconds(5));
        Assert.Equal("samsung", device.CommunicationType);
        Assert.Equal("uuid:tv-1", device.NativeId);
        Assert.Equal("tok", device.Metadata["token"]);
        Assert.Equal("Living Room TV", device.Metadata["name"]);
    }

    [Fact]
    public void AddDevice_ProbeFails_StillRepliedPending_AndDiscoversNothing()
    {
        var discovered = SubscribeToDiscovered();
        var bridge = CreateBridge(host => Task.FromResult(
            new SamsungBridgeActor.ProbeResult(host, null, null, "no /api/v2/ response")));

        bridge.Tell(AddDevice("192.168.1.61"), TestActor);

        Assert.Equal(PluginActionOutcome.Pending, ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5)).Outcome);
        discovered.ExpectNoMsg(TimeSpan.FromMilliseconds(300));
    }

    [Fact]
    public void UnknownAction_RepliesError()
    {
        var bridge = CreateBridge(_ => throw new InvalidOperationException("must not probe"));

        bridge.Tell(new InvokePluginAction("nope", new Dictionary<string, string>()), TestActor);

        Assert.Equal(PluginActionOutcome.Error, ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5)).Outcome);
    }
}
