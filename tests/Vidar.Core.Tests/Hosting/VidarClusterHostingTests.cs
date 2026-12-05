using Akka.Actor;
using Akka.Cluster;
using Akka.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Vidar.Core.Hosting;
using Vidar.Core.Messages;
using Vidar.Core.Plugins;
using Vidar.Core.Sharding;
using Vidar.Core.Webhooks;
using Vidar.Core.Wire;

namespace Vidar.Core.Tests.Hosting;

// The shared bootstrap, checked on the actor system it actually produces (no TestKit): a node that
// binds a random local port and never reaches its seed.
public sealed class VidarClusterHostingTests
{
    private static readonly VidarNodeOptions Node = new("communication-test", "127.0.0.1", 0, "127.0.0.1:1");

    private static async Task WithSystem(Action<IServiceCollection> configure, Func<ActorSystem, Task> assert)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IHostApplicationLifetime, NoLifetime>();
        configure(services);
        await using var provider = services.BuildServiceProvider();
        var hosted = provider.GetServices<IHostedService>().ToList();
        foreach (var service in hosted) await service.StartAsync(CancellationToken.None);
        try
        {
            await assert(provider.GetRequiredService<ActorSystem>());
        }
        finally
        {
            foreach (var service in hosted) await service.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public Task AddVidarCluster_ProducesRolesSerializerBindingAndRestrictedPubSub() =>
        WithSystem(
            services => services.AddAkka(VidarClusterHosting.ActorSystemName, b => b.AddVidarCluster(Node)),
            system =>
            {
                var config = system.Settings.Config;

                // Both roles: the node's own and the one all Vidar nodes share.
                Assert.Equal(new[] { "communication-test", "vidar" }, config.GetStringList("akka.cluster.roles"));
                Assert.Equal(new[] { "communication-test", "vidar" }, Cluster.Get(system).SelfRoles.OrderBy(r => r));

                // Publish-subscribe only among Vidar nodes: the stock seed node has no such role.
                Assert.Equal("vidar", config.GetString("akka.cluster.pub-sub.role"));

                // The wire serializer is bound to IVidarWire, under its fixed id.
                Assert.Equal("vidar-wire",
                    config.GetString("akka.actor.serialization-bindings.\"Vidar.Core.Wire.IVidarWire, Vidar.Core\""));
                var serializer = system.Serialization.FindSerializerForType(typeof(DeviceCommand));
                Assert.IsType<VidarWireSerializer>(serializer);
                Assert.Equal(4201, serializer.Identifier);
                Assert.IsType<VidarWireSerializer>(system.Serialization.FindSerializerForType(typeof(RegisterPlugin)));

                Assert.Equal(new[] { "akka.tcp://vidar@127.0.0.1:1" }, config.GetStringList("akka.cluster.seed-nodes"));
                Assert.Equal("keep-majority", config.GetString("akka.cluster.split-brain-resolver.active-strategy"));
                Assert.Equal("vidar", system.Name);
                return Task.CompletedTask;
            });

    [Fact]
    public Task AddVidarPlugin_JoinsWithThePluginRole_AddsTheProxies_AndStartsTheBridge() =>
        WithSystem(
            services => services.AddVidarPlugin("test", defaultPort: 0, _ => Props.Create(() => new Echo())),
            async system =>
            {
                Assert.Equal(new[] { "communication-test", "vidar" }, Cluster.Get(system).SelfRoles.OrderBy(r => r));
                Assert.Equal("vidar", system.Settings.Config.GetString("akka.cluster.pub-sub.role"));
                Assert.IsType<VidarWireSerializer>(system.Serialization.FindSerializerForType(typeof(DeviceStateUpdate)));

                var registry = ActorRegistry.For(system);
                Assert.True(registry.TryGet<DeviceTwinRegion>(out _));
                Assert.True(registry.TryGet<PluginRegistry>(out _));
                Assert.False(registry.TryGet<WebhookRegistry>(out _));

                var bridge = await system.ActorSelection("/user/test-bridge").ResolveOne(TimeSpan.FromSeconds(5));
                Assert.Equal("pong", await bridge.Ask<string>("ping", TimeSpan.FromSeconds(5)));
            });

    [Fact]
    public Task AddVidarPlugin_WithWebhooks_AddsTheWebhookRegistryProxy_AndHonoursABridgeName() =>
        WithSystem(
            services => services.AddVidarPlugin("hooked", 0, _ => Props.Create(() => new Echo()),
                webhooks: true, bridgeActorName: "custom-name"),
            async system =>
            {
                Assert.True(ActorRegistry.For(system).TryGet<WebhookRegistry>(out _));
                Assert.Contains("communication-hooked", Cluster.Get(system).SelfRoles);
                await system.ActorSelection("/user/custom-name").ResolveOne(TimeSpan.FromSeconds(5));
            });

    [Fact]
    public void NodeOptions_UseTheDefaults_WhenTheEnvironmentIsEmpty()
    {
        var options = VidarNodeOptions.FromEnvironment("communication-shelly", 4054, _ => null);

        Assert.Equal(new VidarNodeOptions("communication-shelly", "localhost", 4054, "localhost:4053"), options);
    }

    [Fact]
    public void NodeOptions_AreOverriddenByTheEnvironment()
    {
        var env = new Dictionary<string, string>
        {
            ["VIDAR_CLUSTER_SEED"] = "lighthouse:4053",
            ["VIDAR_HOSTNAME"] = "vidar-shelly",
            ["VIDAR_AKKA_PORT"] = "5001",
        };

        var options = VidarNodeOptions.FromEnvironment("communication-shelly", 4054, env.GetValueOrDefault);

        Assert.Equal(new VidarNodeOptions("communication-shelly", "vidar-shelly", 5001, "lighthouse:4053"), options);
    }

    [Fact]
    public void PluginRole_IsCommunicationDashId()
    {
        Assert.Equal("communication-zigbee2mqtt", VidarClusterHosting.PluginRole("zigbee2mqtt"));
    }

    // Stands in for the generic host, which the Akka hosted service asks for its lifetime.
    private sealed class NoLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() { }
    }

    private sealed class Echo : ReceiveActor
    {
        public Echo() => Receive<string>(_ => Sender.Tell("pong"));
    }
}
