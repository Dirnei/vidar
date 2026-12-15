using Akka.Actor;
using Akka.Cluster.Hosting;
using Akka.Cluster.Sharding;
using Akka.Hosting;
using MongoDB.Driver;
using Vidar.Core.Hosting;
using Vidar.Core.Model;
using Vidar.Core.Sharding;
using Vidar.Core.Plugins;
using Vidar.Core.Webhooks;
using Vidar.Host.Actors;
using Vidar.Host.History;
using Vidar.Host.Persistence;
using Vidar.Host.Webhooks;

var builder = WebApplication.CreateBuilder(args);

var mongoConnection = Environment.GetEnvironmentVariable("VIDAR_MONGO_CONNECTION") ?? "mongodb://localhost:27017";
var mongoDatabase = Environment.GetEnvironmentVariable("VIDAR_MONGO_DATABASE") ?? "vidar";
var clusterSeed = Environment.GetEnvironmentVariable("VIDAR_CLUSTER_SEED") ?? "localhost:4053";
var hostname = Environment.GetEnvironmentVariable("VIDAR_HOSTNAME") ?? "localhost";

BsonClassMapRegistration.Register();

var mongoClient = new MongoClient(mongoConnection);
var database = mongoClient.GetDatabase(mongoDatabase);

builder.Services.AddSingleton<IMongoDatabase>(database);
builder.Services.AddSingleton<IRoomRepository>(new MongoRoomRepository(database));
builder.Services.AddSingleton<IDeviceRepository>(new MongoDeviceRepository(database));
builder.Services.AddSingleton<IDiscoveredDeviceRepository>(new MongoDiscoveredDeviceRepository(database));
builder.Services.AddSingleton<IDeviceStateRepository>(new MongoDeviceStateRepository(database));
builder.Services.AddSingleton<IGroupRepository>(new MongoGroupRepository(database));
builder.Services.AddSingleton<IHistoryRepository>(new MongoHistoryRepository(database));
// Where recorded state values go. A further destination is one more registration here.
builder.Services.AddSingleton<IStateHistorySink>(new MongoStateHistorySink(database));
builder.Services.AddSingleton<IApplicationConfigRepository>(new MongoApplicationConfigRepository(database));
builder.Services.AddSingleton<IPluginManifestRepository>(new MongoPluginManifestRepository(database));
builder.Services.AddSingleton<IWebhookRouteCache, WebhookRouteCache>();
builder.Services.AddSingleton<Vidar.Host.Api.PluginUiAssetCache>();
// VIDAR_COMMAND_VALIDATION = enforce (default) | warn, read once at startup.
builder.Services.AddSingleton(Vidar.Host.Api.CommandValidationOptions.FromEnvironment());
builder.Services.AddSingleton<IWebhookPayloadRepository>(new MongoWebhookPayloadRepository(database));
builder.Services.AddSingleton<IWebhookEventRepository>(new MongoWebhookEventRepository(database));
builder.Services.AddSingleton<IThresholdRuleRepository>(new MongoThresholdRuleRepository(database));
builder.Services.AddSingleton<IThresholdEventLogRepository>(new MongoThresholdEventLogRepository(database));
builder.Services.AddSingleton<IRoomMappingRepository>(new MongoRoomMappingRepository(database));
// The clock of the energy summary and of "today"; VIDAR_TIMEZONE names the house's zone.
builder.Services.AddSingleton(Vidar.Host.Energy.HouseTime.FromEnvironment());
builder.Services.AddControllers()
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));

builder.Services.AddAkka("vidar", (configBuilder, sp) =>
{
    var stateRepo = sp.GetRequiredService<IDeviceStateRepository>();
    var deviceRepo = sp.GetRequiredService<IDeviceRepository>();
    var discoveredRepo = sp.GetRequiredService<IDiscoveredDeviceRepository>();
    var historyRepo = sp.GetRequiredService<IHistoryRepository>();
    var historySinks = sp.GetServices<IStateHistorySink>().ToList();

    var appRepo = sp.GetRequiredService<IApplicationConfigRepository>();
    var manifestRepo = sp.GetRequiredService<IPluginManifestRepository>();

    var webhookRouteCache = sp.GetRequiredService<IWebhookRouteCache>();
    var webhookPayloads = sp.GetRequiredService<IWebhookPayloadRepository>();
    var webhookRetention = TimeSpan.FromHours(
        int.TryParse(Environment.GetEnvironmentVariable("VIDAR_WEBHOOK_RETENTION_HOURS"), out var h) ? h : 24);

    // Shared with every worker: roles [host, vidar], split brain resolver, the wire serializer
    // and publish-subscribe restricted to Vidar nodes (the stock seed node takes no part in it).
    configBuilder
        .AddVidarCluster(new VidarNodeOptions(VidarClusterHosting.HostRole, hostname, 4053, clusterSeed))
        .WithSingleton<PluginRegistry>(
            "plugin-registry",
            PluginRegistryActor.Props(deviceRepo, appRepo, manifestRepo),
            new ClusterSingletonOptions { Role = "host" })
        .WithShardRegion<DeviceTwinRegion>(
            "device-twin",
            (system, registry, resolver) =>
            {
                return entityId =>
                    DeviceTwinActor.Props(entityId, stateRepo, deviceRepo, historyRepo, historySinks);
            },
            new DeviceTwinMessageExtractor(100),
            new ShardOptions
            {
                Role = "host",
                StateStoreMode = StateStoreMode.DData
            })
        .WithSingleton<WebhookRegistry>(
            "webhook-registry",
            WebhookRegistryActor.Props(webhookRouteCache),
            new ClusterSingletonOptions { Role = "host" })
        .WithActors((system, registry, resolver) =>
        {
            var deviceTwinRegion = registry.Get<DeviceTwinRegion>();
            var discoveryManager = system.ActorOf(DiscoveryManagerActor.Props(discoveredRepo, deviceRepo, deviceTwinRegion), "discovery-manager");
            registry.Register<DiscoveryManagerActor>(discoveryManager);
            var sseManager = system.ActorOf(SseManagerActor.Props(), "sse-manager");
            registry.Register<SseManagerActor>(sseManager);
            var webhookSseActor = system.ActorOf(WebhookEventSseActor.Props(), "webhook-event-sse");
            registry.Register<WebhookEventSseActor>(webhookSseActor);
            var webhookEventRepo = sp.GetRequiredService<IWebhookEventRepository>();
            var webhookRegistryProxy = registry.Get<WebhookRegistry>();
            webhookRegistryProxy.Tell(new SetWebhookDependencies(webhookSseActor, webhookEventRepo), ActorRefs.Nobody);
            var appStatusActor = system.ActorOf(ApplicationStatusActor.Props(), "application-status");
            registry.Register<ApplicationStatusActor>(appStatusActor);
            var energyAdvisor = system.ActorOf(
                EnergyAdvisorActor.Props(deviceRepo, stateRepo, appStatusActor, time: sp.GetRequiredService<TimeProvider>()),
                "energy-advisor");
            registry.Register<EnergyAdvisorActor>(energyAdvisor);
            system.ActorOf(
                WebhookPayloadCleanupActor.Props(webhookPayloads, webhookRetention, TimeSpan.FromHours(1)),
                "webhook-payload-cleanup");
            var thresholdRuleRepo = sp.GetRequiredService<IThresholdRuleRepository>();
            var thresholdEventLogRepo = sp.GetRequiredService<IThresholdEventLogRepository>();
            var thresholdEvaluator = system.ActorOf(ThresholdEvaluatorActor.Props(thresholdRuleRepo, thresholdEventLogRepo), "threshold-evaluator");
            registry.Register<ThresholdEvaluatorActor>(thresholdEvaluator);
        });
});

var app = builder.Build();

// Ensure the "Home" room exists
{
    var roomRepo = app.Services.GetRequiredService<IRoomRepository>();
    if (await roomRepo.GetByIdAsync(RoomConfiguration.HomeId) == null)
        await roomRepo.CreateAsync(new RoomConfiguration { Id = RoomConfiguration.HomeId, Name = "Home", IsHome = true });
}

{
    var db = app.Services.GetRequiredService<IMongoDatabase>();
    await DataMigration.MigrateIfNeededAsync(db);
    // Fill semantic type / shape / device class on documents stored before the capability model.
    var upgraded = await DataMigration.UpgradeCapabilityModelAsync(
        app.Services.GetRequiredService<IDeviceRepository>(),
        app.Services.GetRequiredService<IDiscoveredDeviceRepository>());
    if (upgraded > 0)
        app.Logger.LogInformation("Upgraded capability descriptors / device class on {Count} stored devices", upgraded);
    // VIDAR_STATE_HISTORY_RETENTION_DAYS: state history older than this is removed (default 30,
    // 0 = keep forever). Entries of capabilities declared as kept forever never expire.
    try
    {
        await StateHistoryRetention.EnsureAsync(db, StateHistoryRetention.DaysFromEnvironment(app.Logger), app.Logger);
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "Could not set up the state history retention; nothing expires until the next start");
    }
    app.Logger.LogInformation("Command validation mode: {Mode}",
        app.Services.GetRequiredService<Vidar.Host.Api.CommandValidationOptions>().Mode);
}

app.UseDefaultFiles();
app.UseStaticFiles();
app.MapControllers();
app.MapFallbackToFile("index.html");
app.Run();
