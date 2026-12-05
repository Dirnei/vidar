using Vidar.Communication.Spotify;
using Vidar.Core.Hosting;

var builder = Host.CreateApplicationBuilder(args);

var tokenFilePath = Environment.GetEnvironmentVariable("VIDAR_SPOTIFY_TOKEN_PATH") ?? "/data/spotify-token.json";
var volumePath = Environment.GetEnvironmentVariable("VIDAR_SPOTIFY_VOLUME_PATH") ?? "/data/spotify-volumes.json";

// Joins the cluster as "communication-spotify" (VIDAR_CLUSTER_SEED, VIDAR_HOSTNAME, VIDAR_AKKA_PORT,
// default port 4065) and starts the bridge actor "spotify-bridge".
builder.Services.AddVidarPlugin("spotify", defaultPort: 4065,
    _ => SpotifyBridgeActor.Props(tokenFilePath, volumePath),
    webhooks: true);

var host = builder.Build();
await host.RunAsync();
