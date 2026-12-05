using Vidar.Communication.UniFi;
using Vidar.Core.Hosting;

var builder = Host.CreateApplicationBuilder(args);

var hostUrl = Environment.GetEnvironmentVariable("VIDAR_HOST_URL") ?? "http://vidar-host:8080";

// Joins the cluster as "communication-unifi" (VIDAR_CLUSTER_SEED, VIDAR_HOSTNAME, VIDAR_AKKA_PORT,
// default port 4056) and starts the bridge actor "unifi-bridge".
builder.Services.AddVidarPlugin("unifi", defaultPort: 4056,
    _ => UniFiBridgeActor.Props(hostUrl),
    webhooks: true);

var host = builder.Build();
await host.RunAsync();
