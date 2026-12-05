using Akka.Actor;
using Akka.Cluster;
using Akka.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Vidar.Core.Hosting;
using Vidar.Core.Messages;
using Vidar.Core.Wire;

namespace Vidar.Host.Tests;

// The host joins through the same bootstrap as the workers, with the options Program.cs passes.
public sealed class HostClusterRolesTests
{
    [Fact]
    public async Task HostNode_KeepsTheHostRole_AndSharesThePlatformSetup()
    {
        Assert.Equal("host", VidarClusterHosting.HostRole);

        using var host = Microsoft.Extensions.Hosting.Host.CreateDefaultBuilder()
            .ConfigureServices(services => services.AddAkka(VidarClusterHosting.ActorSystemName, builder =>
                builder.AddVidarCluster(new VidarNodeOptions(VidarClusterHosting.HostRole, "127.0.0.1", 0, "127.0.0.1:1"))))
            .Build();
        await host.StartAsync();
        try
        {
            var system = host.Services.GetRequiredService<ActorSystem>();

            // Singletons and the shard region are pinned to "host"; pub-sub runs on "vidar".
            Assert.Contains("host", Cluster.Get(system).SelfRoles);
            Assert.Contains("vidar", Cluster.Get(system).SelfRoles);
            Assert.Equal("vidar", system.Settings.Config.GetString("akka.cluster.pub-sub.role"));
            Assert.IsType<VidarWireSerializer>(system.Serialization.FindSerializerForType(typeof(DeviceCommand)));
        }
        finally
        {
            await host.StopAsync();
        }
    }
}
