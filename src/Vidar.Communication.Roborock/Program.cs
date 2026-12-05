using Vidar.Communication.Roborock;
using Vidar.Core.Hosting;

var builder = Host.CreateApplicationBuilder(args);

var mqttHost = Environment.GetEnvironmentVariable("VIDAR_MQTT_HOST") ?? "emqx";
var mqttPort = int.Parse(Environment.GetEnvironmentVariable("VIDAR_MQTT_PORT") ?? "1883");
var roborockBaseTopic = Environment.GetEnvironmentVariable("VIDAR_ROBOROCK_BASE_TOPIC") ?? "roborock2mqtt";

// Sign-in goes through the sidecar's /auth endpoints (it owns the cloud protocol); this worker
// only relays the user's credentials once and stores the resulting token through the host.
var roborock2mqttUrl = Environment.GetEnvironmentVariable("ROBOROCK2MQTT_URL") ?? "http://roborock2mqtt:8895";
var roborockAuth = new SidecarRoborockAuth(new HttpClient { BaseAddress = new Uri(roborock2mqttUrl) });

// Joins the cluster as "communication-roborock" (VIDAR_CLUSTER_SEED, VIDAR_HOSTNAME, VIDAR_AKKA_PORT,
// default port 4060) and starts the bridge actor "roborock-bridge".
builder.Services.AddVidarPlugin("roborock", defaultPort: 4060,
    _ => RoborockBridgeActor.Props(mqttHost, mqttPort, roborockBaseTopic, roborockAuth));

var host = builder.Build();
await host.RunAsync();
