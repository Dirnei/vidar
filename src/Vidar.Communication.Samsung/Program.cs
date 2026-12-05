using Vidar.Communication.Samsung;
using Vidar.Core.Hosting;

var builder = Host.CreateApplicationBuilder(args);

// Joins the cluster as "communication-samsung" (VIDAR_CLUSTER_SEED, VIDAR_HOSTNAME, VIDAR_AKKA_PORT,
// default port 4068) and starts the bridge actor "samsung-bridge".
builder.Services.AddVidarPlugin("samsung", defaultPort: 4068,
    _ => SamsungBridgeActor.Props());

var host = builder.Build();
await host.RunAsync();
