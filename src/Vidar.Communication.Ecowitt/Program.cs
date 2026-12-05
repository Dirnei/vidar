using Vidar.Communication.Ecowitt;
using Vidar.Core.Hosting;

var builder = Host.CreateApplicationBuilder(args);

// Joins the cluster as "communication-ecowitt" (VIDAR_CLUSTER_SEED, VIDAR_HOSTNAME, VIDAR_AKKA_PORT,
// default port 4061) and starts the bridge actor "ecowitt-bridge".
builder.Services.AddVidarPlugin("ecowitt", defaultPort: 4061,
    _ => EcowittBridgeActor.Props());

var host = builder.Build();
await host.RunAsync();
