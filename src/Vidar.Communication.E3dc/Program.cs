using Vidar.Communication.E3dc;
using Vidar.Core.Hosting;

var builder = Host.CreateApplicationBuilder(args);

// Joins the cluster as "communication-e3dc" (VIDAR_CLUSTER_SEED, VIDAR_HOSTNAME, VIDAR_AKKA_PORT,
// default port 4058) and starts the bridge actor "e3dc-bridge".
builder.Services.AddVidarPlugin("e3dc", defaultPort: 4058,
    _ => E3dcBridgeActor.Props());

var host = builder.Build();
await host.RunAsync();
