using Akka.Actor;
using Akka.Cluster.Hosting;
using Akka.Event;
using Akka.Hosting;
using Akka.Remote.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Vidar.Core.Plugins;
using Vidar.Core.Sharding;
using Vidar.Core.Webhooks;
using Vidar.Core.Wire;

namespace Vidar.Core.Hosting;

/// <summary>
/// How one Vidar node joins the cluster: its own role, the address it is reached at and the seed.
/// </summary>
public sealed record VidarNodeOptions(string Role, string Hostname, int Port, string Seed)
{
    public const string SeedVariable = "VIDAR_CLUSTER_SEED";
    public const string HostnameVariable = "VIDAR_HOSTNAME";
    public const string PortVariable = "VIDAR_AKKA_PORT";

    /// <summary>
    /// Reads <c>VIDAR_CLUSTER_SEED</c> (default <c>localhost:4053</c>), <c>VIDAR_HOSTNAME</c>
    /// (default <c>localhost</c>) and <c>VIDAR_AKKA_PORT</c> (default <paramref name="defaultPort"/>).
    /// </summary>
    public static VidarNodeOptions FromEnvironment(string role, int defaultPort, Func<string, string?>? environment = null)
    {
        var env = environment ?? Environment.GetEnvironmentVariable;
        return new VidarNodeOptions(
            role,
            env(HostnameVariable) ?? "localhost",
            int.Parse(env(PortVariable) ?? defaultPort.ToString()),
            env(SeedVariable) ?? "localhost:4053");
    }
}

/// <summary>
/// The one cluster setup every Vidar node shares, so the host and all workers agree on the split
/// brain resolver, the wire serializer and who takes part in publish-subscribe.
/// </summary>
public static class VidarClusterHosting
{
    public const string ActorSystemName = "vidar";

    /// <summary>
    /// The role every Vidar node carries next to its own. Publish-subscribe is restricted to it,
    /// which keeps the mediators from gossiping to the seed node: that is a stock image without
    /// any Vidar code and without the publish-subscribe serializer.
    /// </summary>
    public const string PlatformRole = "vidar";

    /// <summary>The role of the host; the device twins and the registries live there.</summary>
    public const string HostRole = "host";

    // Akka.Remote discards any message above its frame size (128 kB by default) and the sender
    // only sees a timeout. A camera snapshot is a few hundred kB once JSON-encoded, so the limit
    // is raised on every Vidar node. Buffers must be at least as large as one frame.
    public const string RemoteFrameHocon = @"
akka.remote.dot-netty.tcp {
  maximum-frame-size = 4000000b
  send-buffer-size = 8000000b
  receive-buffer-size = 8000000b
}";

    /// <summary>The cluster role of the worker of plugin <paramref name="pluginId"/>.</summary>
    public static string PluginRole(string pluginId) => $"communication-{pluginId}";

    /// <summary>
    /// Remoting, clustering with the roles <c>[options.Role, "vidar"]</c>, the split brain
    /// resolver, the wire serializer bound to <see cref="IVidarWire"/>, and publish-subscribe
    /// among the nodes with role <c>vidar</c>. Used by the host and by every worker.
    /// </summary>
    public static AkkaConfigurationBuilder AddVidarCluster(this AkkaConfigurationBuilder builder, VidarNodeOptions options)
    {
        builder.AddHocon(ClusterDefaults.SplitBrainResolverHocon, HoconAddMode.Prepend);
        builder.AddHocon(VidarWireSerializer.Hocon, HoconAddMode.Prepend);
        builder.AddHocon(RemoteFrameHocon, HoconAddMode.Prepend);

        return builder
            .WithRemoting(options.Hostname, options.Port)
            .WithClustering(new ClusterOptions
            {
                SeedNodes = [$"akka.tcp://{ActorSystemName}@{options.Seed}"],
                Roles = [options.Role, PlatformRole],
            })
            .WithDistributedPubSub(PlatformRole)
            .AddStartup((system, _) =>
            {
                // A message that is neither a wire message nor declared host-local would cross
                // the cluster through the default serializer, with CLR type names in the payload.
                var unmarked = WireManifests.UnclassifiedMessageTypes();
                if (unmarked.Count > 0)
                    system.Log.Warning(
                        "Messages without a wire manifest (not IVidarWire, not declared host-local): {0}",
                        string.Join(", ", unmarked.Select(t => t.Name)));
            });
    }

    /// <summary>
    /// Everything a plugin worker needs, in one call: joins the cluster with the role
    /// <c>communication-&lt;pluginId&gt;</c> (see <see cref="AddVidarCluster"/>), reachable at
    /// <c>VIDAR_HOSTNAME</c>:<c>VIDAR_AKKA_PORT</c> (falling back to <paramref name="defaultPort"/>)
    /// through the seed <c>VIDAR_CLUSTER_SEED</c>; adds the proxies to the device twins and to the
    /// plugin registry; and starts the plugin's main actor as <c>&lt;pluginId&gt;-bridge</c>.
    /// </summary>
    /// <param name="bridge">Builds the props of the plugin's main actor (a <see cref="PluginActorBase"/>).</param>
    /// <param name="webhooks">Also add the proxy to the webhook registry, for a plugin that
    /// receives webhooks or OAuth callbacks through the host.</param>
    /// <param name="bridgeActorName">Only for a main actor that is not named <c>&lt;pluginId&gt;-bridge</c>.</param>
    public static IServiceCollection AddVidarPlugin(this IServiceCollection services, string pluginId,
        int defaultPort, Func<IServiceProvider, Props> bridge, bool webhooks = false, string? bridgeActorName = null)
    {
        var options = VidarNodeOptions.FromEnvironment(PluginRole(pluginId), defaultPort);

        return services.AddAkka(ActorSystemName, (builder, provider) =>
        {
            builder
                .AddVidarCluster(options)
                .WithShardRegionProxy<DeviceTwinRegion>("device-twin", HostRole, new DeviceTwinMessageExtractor(100));

            if (webhooks)
                builder.WithSingletonProxy<WebhookRegistry>("webhook-registry", new ClusterSingletonOptions { Role = HostRole });

            builder
                .WithSingletonProxy<PluginRegistry>("plugin-registry", new ClusterSingletonOptions { Role = HostRole })
                .WithActors((system, _, _) =>
                {
                    system.ActorOf(bridge(provider), bridgeActorName ?? $"{pluginId}-bridge");
                });
        });
    }
}
