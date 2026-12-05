using Vidar.Communication.Zigbee2Mqtt;
using Vidar.Core.Hosting;

var builder = Host.CreateApplicationBuilder(args);

var mqttHost = Environment.GetEnvironmentVariable("VIDAR_MQTT_HOST") ?? "localhost";
var mqttPort = int.Parse(Environment.GetEnvironmentVariable("VIDAR_MQTT_PORT") ?? "1883");
var mqttUser = Environment.GetEnvironmentVariable("VIDAR_MQTT_USER");
var mqttPassword = Environment.GetEnvironmentVariable("VIDAR_MQTT_PASSWORD");
var baseTopic = Environment.GetEnvironmentVariable("VIDAR_Z2M_BASE_TOPIC") ?? "zigbee2mqtt";

var mqttConfig = new Zigbee2MqttConfig(mqttHost, mqttPort, mqttUser, mqttPassword, baseTopic);

// Joins the cluster as "communication-zigbee2mqtt" (VIDAR_CLUSTER_SEED, VIDAR_HOSTNAME, VIDAR_AKKA_PORT,
// default port 4055) and starts the bridge actor "zigbee2mqtt-bridge".
builder.Services.AddVidarPlugin("zigbee2mqtt", defaultPort: 4055,
    _ => Zigbee2MqttBridgeActor.Props(mqttConfig));

var host = builder.Build();
await host.RunAsync();
