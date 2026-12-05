using Vidar.Communication.HomeConnect;
using Vidar.Core.Hosting;

var builder = Host.CreateApplicationBuilder(args);

// Joins the cluster as "communication-homeconnect" (VIDAR_CLUSTER_SEED, VIDAR_HOSTNAME, VIDAR_AKKA_PORT,
// default port 4057) and starts the bridge actor "homeconnect-bridge".
builder.Services.AddVidarPlugin("homeconnect", defaultPort: 4057,
    _ => HomeConnectBridgeActor.Props(),
    webhooks: true);

var host = builder.Build();
await host.RunAsync();
