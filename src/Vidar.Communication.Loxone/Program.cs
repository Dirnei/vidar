using Vidar.Communication.Loxone;
using Vidar.Core.Hosting;

var builder = Host.CreateApplicationBuilder(args);

// Loxone Miniservers are reached over a local WebSocket, bridged to the local MQTT broker by
// the standalone `loxone2mqtt` sidecar. This worker consumes that broker; the WS/token protocol
// lives entirely in the sidecar.
var mqttHost = Environment.GetEnvironmentVariable("VIDAR_MQTT_HOST") ?? "emqx";
var mqttPort = int.Parse(Environment.GetEnvironmentVariable("VIDAR_MQTT_PORT") ?? "1883");
var baseTopic = Environment.GetEnvironmentVariable("VIDAR_LOXONE_BASE_TOPIC") ?? "loxone2mqtt";

// Adding a Miniserver is validated through the sidecar's /auth endpoint (it owns the token
// protocol); this worker stores the resulting Miniserver list through the host.
var loxone2mqttUrl = Environment.GetEnvironmentVariable("LOXONE2MQTT_URL") ?? "http://loxone2mqtt:8897";
var loxoneSidecar = new LoxoneSidecar(new HttpClient { BaseAddress = new Uri(loxone2mqttUrl) });

// Joins the cluster as "communication-loxone" (VIDAR_CLUSTER_SEED, VIDAR_HOSTNAME, VIDAR_AKKA_PORT,
// default port 4064) and starts the bridge actor "loxone-bridge".
builder.Services.AddVidarPlugin("loxone", defaultPort: 4064,
    _ => LoxoneBridgeActor.Props(mqttHost, mqttPort, baseTopic, loxoneSidecar));

var host = builder.Build();
await host.RunAsync();
