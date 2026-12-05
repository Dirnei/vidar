using Vidar.Communication.Dyson;
using Vidar.Core.Hosting;

var builder = Host.CreateApplicationBuilder(args);

// Dyson devices are bridged to the local MQTT broker by the standalone `dyson2mqtt` sidecar.
// This worker consumes that broker; the cloud (AWS IoT) connection lives entirely in the sidecar.
var mqttHost = Environment.GetEnvironmentVariable("VIDAR_MQTT_HOST") ?? "emqx";
var mqttPort = int.Parse(Environment.GetEnvironmentVariable("VIDAR_MQTT_PORT") ?? "1883");
var dysonBaseTopic = Environment.GetEnvironmentVariable("VIDAR_DYSON_BASE_TOPIC") ?? "dyson2mqtt";

// The MyDyson account sign-in (email code + password) is the one thing this worker does against
// the Dyson cloud itself; the resulting token and device list are stored through the host.
var dysonCloud = new DysonCloudClient(new HttpClient { BaseAddress = new Uri("https://appapi.cp.dyson.com") });

// Joins the cluster as "communication-dyson" (VIDAR_CLUSTER_SEED, VIDAR_HOSTNAME, VIDAR_AKKA_PORT,
// default port 4059) and starts the bridge actor "dyson-bridge".
builder.Services.AddVidarPlugin("dyson", defaultPort: 4059,
    _ => DysonBridgeActor.Props(mqttHost, mqttPort, dysonBaseTopic, dysonCloud));

var host = builder.Build();
await host.RunAsync();
