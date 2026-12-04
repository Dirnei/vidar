using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Configuration;
using Akka.Hosting;
using Akka.TestKit;
using Akka.TestKit.Xunit2;
using Vidar.Core.Messages;
using Vidar.Core.Plugins;
using Vidar.Core.Sharding;

namespace Vidar.Communication.Bambu.Tests;

// The add-device action: the bridge probes the printer and answers the asker with the real
// outcome once the probe finishes. The MQTT probe itself is replaced by a stub.
public sealed class BambuBridgeActorTests : TestKit
{
    private static readonly Config TestConfig = ConfigurationFactory.ParseString(@"
        akka {
            actor.provider = cluster
            remote.dot-netty.tcp {
                hostname = ""127.0.0.1""
                port = 0
            }
            cluster {
                seed-nodes = [""akka.tcp://BambuBridgeActorTests@127.0.0.1:2565""]
                auto-down-unreachable-after = 5s
            }
        }
    ").WithFallback(DistributedPubSub.DefaultConfig());

    public BambuBridgeActorTests() : base(TestConfig, "BambuBridgeActorTests") { }

    private IActorRef CreateBridge(Func<string, string, Task<BambuBridgeActor.ProbeResult>> probe)
    {
        var registry = ActorRegistry.For(Sys);
        registry.Register<PluginRegistry>(CreateTestProbe());
        registry.Register<DeviceTwinRegion>(CreateTestProbe());
        return Sys.ActorOf(BambuBridgeActor.Props(probe));
    }

    private TestProbe SubscribeToDiscovered()
    {
        var probe = CreateTestProbe();
        DistributedPubSub.Get(Sys).Mediator.Tell(new Subscribe("device-discovered", probe), probe);
        probe.ExpectMsg<SubscribeAck>();
        return probe;
    }

    private static InvokePluginAction AddDevice(string host, string accessCode) =>
        new("add-device", new Dictionary<string, string> { ["host"] = host, ["accessCode"] = accessCode });

    [Fact]
    public void Manifest_DeclaresAddDeviceWithRequiredHostAndSecretAccessCode()
    {
        var manifest = BambuBridgeActor.ManifestDefinition;

        Assert.Equal("Bambu Lab", manifest.DisplayName);
        Assert.Empty(manifest.Settings);
        var action = Assert.Single(manifest.Actions);
        Assert.Equal("add-device", action.Id);
        Assert.Equal(PluginActionKind.AddDevice, action.Kind);
        Assert.Equal(new[] { "host", "accessCode" }, action.Inputs.Select(i => i.Key));
        Assert.All(action.Inputs, i => Assert.True(i.Required));
        Assert.False(action.Inputs[0].IsSecret);
        Assert.True(action.Inputs[1].IsSecret);
    }

    // The device page offers exactly the per-device settings a plugin declares; changing one
    // re-registers the device, and this bridge takes the new address from the registration.
    [Fact]
    public void Manifest_DeclaresHostAsDeviceSetting()
    {
        var host = Assert.Single(BambuBridgeActor.ManifestDefinition.DeviceSettings!);
        Assert.Equal("host", host.Key);
        Assert.Equal(PluginFieldType.Text, host.Type);
        Assert.False(host.IsSecret);
    }

    [Fact]
    public void AddDevice_ProbeSucceeds_DiscoversPrinterAndRepliesOk()
    {
        var discovered = SubscribeToDiscovered();
        var bridge = CreateBridge((host, code) => Task.FromResult(
            new BambuBridgeActor.ProbeResult(host, code, "00M09A1234567890", "X1C", "{\"print\":{}}", null)));

        bridge.Tell(AddDevice("192.168.1.50", "acc3ssc0de"), TestActor);

        var result = ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5));
        Assert.Equal(PluginActionOutcome.Ok, result.Outcome);
        Assert.Contains("X1C (00M09A1234567890)", result.Message);
        Assert.DoesNotContain("acc3ssc0de", result.Message);

        var device = discovered.ExpectMsg<DeviceDiscovered>(TimeSpan.FromSeconds(5));
        Assert.Equal("bambu", device.CommunicationType);
        Assert.Equal("00M09A1234567890", device.NativeId);
        Assert.Equal("192.168.1.50", device.Metadata["host"]);
        Assert.Equal("acc3ssc0de", device.Metadata["accessCode"]);
    }

    [Fact]
    public void AddDevice_ProbeReportsError_RepliesErrorWithTheReason()
    {
        var discovered = SubscribeToDiscovered();
        var bridge = CreateBridge((host, code) => Task.FromResult(
            new BambuBridgeActor.ProbeResult(host, code, null, null, null, "connect failed: BadUserNameOrPassword")));

        bridge.Tell(AddDevice("192.168.1.50", "wrongcode"), TestActor);

        var result = ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5));
        Assert.Equal(PluginActionOutcome.Error, result.Outcome);
        Assert.Contains("connect failed: BadUserNameOrPassword", result.Message);
        Assert.DoesNotContain("wrongcode", result.Message);
        discovered.ExpectNoMsg(TimeSpan.FromMilliseconds(300));
    }

    [Fact]
    public void AddDevice_ProbeThrows_RepliesError()
    {
        var bridge = CreateBridge((_, _) =>
            Task.FromException<BambuBridgeActor.ProbeResult>(new InvalidOperationException("No route to host")));

        bridge.Tell(AddDevice("192.168.1.51", "acc3ssc0de"), TestActor);

        var result = ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5));
        Assert.Equal(PluginActionOutcome.Error, result.Outcome);
        Assert.Contains("No route to host", result.Message);
    }

    [Fact]
    public void UnknownAction_RepliesError()
    {
        var bridge = CreateBridge((_, _) => throw new InvalidOperationException("must not probe"));

        bridge.Tell(new InvokePluginAction("nope", new Dictionary<string, string>()), TestActor);

        Assert.Equal(PluginActionOutcome.Error, ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5)).Outcome);
    }

    // The host asks the owning plugin for a snapshot. The base class answers "no image" for any
    // plugin; this bridge overrides that hook, and for a printer it has no connection to it says so.
    [Fact]
    public void CaptureSnapshot_ForUnknownPrinter_RepliesEmptyResultWithReason()
    {
        var bridge = CreateBridge((_, _) => throw new InvalidOperationException("not used"));

        bridge.Tell(new CaptureSnapshot("NOPE"), TestActor);

        var result = ExpectMsg<SnapshotResult>(TimeSpan.FromSeconds(5));
        Assert.Null(result.Jpeg);
        Assert.False(string.IsNullOrWhiteSpace(result.Reason));
    }

    // The address is read from the device's settings only; the registration has no Host field.
    [Fact]
    public void AddDevice_DiscoveredMetadata_CarriesHost()
    {
        var discovered = SubscribeToDiscovered();
        var bridge = CreateBridge((host, code) => Task.FromResult(
            new BambuBridgeActor.ProbeResult(host, code, "SER1", null, "{}", null)));

        bridge.Tell(AddDevice("192.0.2.50", "code"), TestActor);
        ExpectMsg<PluginActionResult>(TimeSpan.FromSeconds(5));

        Assert.Equal("192.0.2.50", discovered.ExpectMsg<DeviceDiscovered>(TimeSpan.FromSeconds(5)).Metadata["host"]);
    }
}
