using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Configuration;
using Akka.Hosting;
using Akka.TestKit;
using Akka.TestKit.Xunit2;
using Vidar.Core.Messages;
using Vidar.Core.Plugins;
using Vidar.Core.Sharding;
using Vidar.Core.Wire;

namespace Vidar.Core.Tests.Plugins;

// The protocol handshake and typed state reporting of PluginActorBase.
public sealed class PluginActorBaseWireTests : TestKit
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

    public PluginActorBaseWireTests() : base(TestConfig, "PluginActorBaseWireTests") { }

    private sealed record DoReportObject(Guid DeviceId, string Key, object? Value);
    private sealed record DoReportTyped(Guid DeviceId, string Key, CapabilityValue Value);

    private class WirePlugin : PluginActorBase
    {
        protected override string PluginId => "wire-plugin";

        public WirePlugin()
        {
            Receive<DoReportObject>(msg => ReportState(msg.DeviceId, msg.Key, msg.Value));
            Receive<DoReportTyped>(msg => ReportState(msg.DeviceId, msg.Key, msg.Value));
        }
    }

    // Retries a refused registration quickly so the test does not wait a minute.
    private sealed class FastRetryPlugin : WirePlugin
    {
        protected override TimeSpan RejectedRetryInterval => TimeSpan.FromMilliseconds(300);
    }

    private (TestProbe Registry, TestProbe Shard) RegisterProbes()
    {
        var registry = CreateTestProbe();
        var shard = CreateTestProbe();
        var actorRegistry = ActorRegistry.For(Sys);
        actorRegistry.Register<PluginRegistry>(registry);
        actorRegistry.Register<DeviceTwinRegion>(shard);
        return (registry, shard);
    }

    [Fact]
    public void Registration_StatesTheProtocolVersion()
    {
        var (registry, _) = RegisterProbes();

        Sys.ActorOf(Props.Create(() => new WirePlugin()));

        Assert.Equal(WireProtocol.Version, registry.ExpectMsg<RegisterPlugin>().ProtocolVersion);
    }

    [Fact]
    public void Rejected_RetriesRegistrationAfterTheRetryInterval()
    {
        var (registry, _) = RegisterProbes();
        var plugin = Sys.ActorOf(Props.Create(() => new FastRetryPlugin()));
        registry.ExpectMsg<RegisterPlugin>();

        plugin.Tell(new PluginRejected("wire-plugin", "Built for plugin protocol 2; this platform uses 1"));

        registry.ExpectNoMsg(TimeSpan.FromMilliseconds(150));
        var retry = registry.ExpectMsg<RegisterPlugin>(TimeSpan.FromSeconds(3));
        Assert.Equal("wire-plugin", retry.PluginId);
        Assert.False(retry.ManifestOnly);

        // Refused again: it keeps trying at the same slow pace.
        plugin.Tell(new PluginRejected("wire-plugin", "still not compatible"));
        registry.ExpectMsg<RegisterPlugin>(TimeSpan.FromSeconds(3));
    }

    [Fact]
    public void Rejected_ByDefault_DoesNotRetryWithinTheMinute()
    {
        var (registry, _) = RegisterProbes();
        var plugin = Sys.ActorOf(Props.Create(() => new WirePlugin()));
        registry.ExpectMsg<RegisterPlugin>();

        plugin.Tell(new PluginRejected("wire-plugin", "Built for plugin protocol 2; this platform uses 1"));

        registry.ExpectNoMsg(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public void Rejected_ThenRegistered_StopsRetrying()
    {
        var (registry, _) = RegisterProbes();
        var plugin = Sys.ActorOf(Props.Create(() => new FastRetryPlugin()));
        registry.ExpectMsg<RegisterPlugin>();

        plugin.Tell(new PluginRejected("wire-plugin", "not compatible"));
        plugin.Tell(new PluginRegistered("wire-plugin", true, new Dictionary<string, string>(), []));

        registry.ExpectNoMsg(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void ReportState_TypedValue_IsSentAsItIs()
    {
        var (registry, shard) = RegisterProbes();
        var plugin = Sys.ActorOf(Props.Create(() => new WirePlugin()));
        registry.ExpectMsg<RegisterPlugin>();
        var deviceId = Guid.NewGuid();

        plugin.Tell(new DoReportTyped(deviceId, "temperature", 21.5));

        var update = shard.ExpectMsg<DeviceStateUpdate>();
        Assert.Equal(CapabilityValue.Number(21.5), update.Value);
    }

    [Fact]
    public void ReportState_ObjectOverload_ConvertsBoxedValuesDictionariesAndNull()
    {
        var (registry, shard) = RegisterProbes();
        var plugin = Sys.ActorOf(Props.Create(() => new WirePlugin()));
        registry.ExpectMsg<RegisterPlugin>();
        var deviceId = Guid.NewGuid();

        plugin.Tell(new DoReportObject(deviceId, "volume", 30L));
        Assert.Equal(CapabilityValue.Number(30), shard.ExpectMsg<DeviceStateUpdate>().Value);

        plugin.Tell(new DoReportObject(deviceId, "light", new Dictionary<string, object> { ["on"] = true, ["brightness"] = 50 }));
        var light = shard.ExpectMsg<DeviceStateUpdate>().Value;
        Assert.True(light.TryGetField("brightness", out var brightness));
        Assert.Equal(50, brightness.AsInt32());

        plugin.Tell(new DoReportObject(deviceId, "now_playing", null));
        Assert.True(shard.ExpectMsg<DeviceStateUpdate>().Value.IsNone);
    }

    [Fact]
    public void ReportState_UnsupportedValue_FailsNamingTheType_AndReportsNothing()
    {
        var (registry, shard) = RegisterProbes();
        var plugin = Sys.ActorOf(Props.Create(() => new WirePlugin()));
        registry.ExpectMsg<RegisterPlugin>();

        EventFilter.Exception<ArgumentException>(contains: "System.DateTime").ExpectOne(() =>
            plugin.Tell(new DoReportObject(Guid.NewGuid(), "seen", DateTime.UtcNow)));

        shard.ExpectNoMsg(TimeSpan.FromMilliseconds(300));
    }
}
