using Vidar.Communication.CalDav;
using Vidar.Core.Hosting;

var builder = Host.CreateApplicationBuilder(args);

// Joins the cluster as "communication-caldav" (VIDAR_CLUSTER_SEED, VIDAR_HOSTNAME, VIDAR_AKKA_PORT,
// default port 4072) and starts the bridge actor "caldav-bridge". The HTTP client lives as long as
// the process and does not follow redirects itself: it would leave the credentials behind (see
// CalDavClient). "Today" is the day of the process's time zone (TZ).
builder.Services.AddVidarPlugin("caldav", defaultPort: 4072,
    _ => CalDavBridgeActor.Props(
        new CalDavClient(new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(30),
        }),
        TimeProvider.System));

var host = builder.Build();
await host.RunAsync();
