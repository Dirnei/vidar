using Vidar.Communication.Shelly;
using Vidar.Core.Hosting;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddSingleton(new ShellyHttpClient(new HttpClient()));

// Joins the cluster as "communication-shelly" (VIDAR_CLUSTER_SEED, VIDAR_HOSTNAME, VIDAR_AKKA_PORT,
// default port 4054) and starts the bridge actor "shelly-bridge".
builder.Services.AddVidarPlugin("shelly", defaultPort: 4054,
    sp => ShellyBridgeActor.Props(sp.GetRequiredService<ShellyHttpClient>()));

var host = builder.Build();
await host.RunAsync();
