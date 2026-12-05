using Vidar.Communication.Dreo;
using Vidar.Core.Hosting;

var builder = Host.CreateApplicationBuilder(args);

// Dreo ceiling fans are cloud-only and are bridged to the local MQTT broker by the standalone
// `dreo2mqtt` sidecar. This worker consumes that broker; the cloud connection lives entirely
// in the sidecar.
var mqttHost = Environment.GetEnvironmentVariable("VIDAR_MQTT_HOST") ?? "emqx";
var mqttPort = int.Parse(Environment.GetEnvironmentVariable("VIDAR_MQTT_PORT") ?? "1883");
var dreoBaseTopic = Environment.GetEnvironmentVariable("VIDAR_DREO_BASE_TOPIC") ?? "dreo2mqtt";

// Sign-in goes through the sidecar's /auth endpoint (it owns the cloud protocol); this worker
// only relays the user's credentials once and stores the resulting token through the host.
var dreo2mqttUrl = Environment.GetEnvironmentVariable("DREO2MQTT_URL") ?? "http://dreo2mqtt:8896";
var dreoAuth = new SidecarDreoAuth(new HttpClient { BaseAddress = new Uri(dreo2mqttUrl) });

// Joins the cluster as "communication-dreo" (VIDAR_CLUSTER_SEED, VIDAR_HOSTNAME, VIDAR_AKKA_PORT,
// default port 4063) and starts the bridge actor "dreo-bridge".
builder.Services.AddVidarPlugin("dreo", defaultPort: 4063,
    _ => DreoBridgeActor.Props(mqttHost, mqttPort, dreoBaseTopic, dreoAuth));

var host = builder.Build();
await host.RunAsync();
