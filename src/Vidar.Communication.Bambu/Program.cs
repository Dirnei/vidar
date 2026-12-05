using Vidar.Communication.Bambu;
using Vidar.Core.Hosting;

var builder = Host.CreateApplicationBuilder(args);

// Joins the cluster as "communication-bambu" (VIDAR_CLUSTER_SEED, VIDAR_HOSTNAME, VIDAR_AKKA_PORT,
// default port 4062) and starts the bridge actor "bambu-bridge".
builder.Services.AddVidarPlugin("bambu", defaultPort: 4062,
    _ => BambuBridgeActor.Props());

var host = builder.Build();
await host.RunAsync();
