using Vidar.Communication.Govee;
using Vidar.Core.Hosting;

var builder = Host.CreateApplicationBuilder(args);

// Joins the cluster as "communication-govee" (VIDAR_CLUSTER_SEED, VIDAR_HOSTNAME, VIDAR_AKKA_PORT,
// default port 4071) and starts the bridge actor "govee-bridge". The one UDP socket (port 4002,
// where lamps send their answers) and the HTTP client live as long as the process.
builder.Services.AddVidarPlugin("govee", defaultPort: 4071,
    _ => GoveeBridgeActor.Props(
        new GoveeLanSocket(),
        new GoveeCloudClient(new HttpClient { Timeout = TimeSpan.FromSeconds(10) }),
        TimeProvider.System));

var host = builder.Build();
await host.RunAsync();
