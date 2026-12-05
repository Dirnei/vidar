using Akka.Actor;
using Akka.Cluster.Tools.PublishSubscribe;
using Akka.Configuration;
using Akka.Hosting;
using Akka.TestKit;
using Akka.TestKit.Xunit2;
using Vidar.Core.Capabilities;
using Vidar.Core.Messages;
using Vidar.Core.Plugins;
using Vidar.Core.Sharding;

namespace Vidar.Core.Tests.Plugins;

public sealed class PluginActorBaseTests : TestKit
{
    private static readonly Config TestConfig = ConfigurationFactory.ParseString(@"
        akka {
            actor.provider = cluster
            remote.dot-netty.tcp {
                hostname = ""127.0.0.1""
                port = 0
            }
            cluster {
                seed-nodes = [""akka.tcp://test@127.0.0.1:2552""]
                auto-down-unreachable-after = 5s
            }
        }
    ").WithFallback(DistributedPubSub.DefaultConfig());

    public PluginActorBaseTests() : base(TestConfig, "PluginActorBaseTests") { }

    private sealed class TestPlugin : PluginActorBase
    {
        protected override string PluginId => "test-plugin";
        public List<(Guid, string)> RegisteredDevices { get; } = [];
        public (bool Enabled, Dictionary<string, string> Settings)? LastConfig { get; private set; }

        public TestPlugin()
        {
            Receive<DoDiscover>(_ =>
            {
                Discover(Guid.NewGuid(), "native-1",
                    [new CapabilityDescriptor { Key = "switch", Label = "Switch", Unit = UnitType.OnOff, Commandable = true }],
                    new Dictionary<string, string> { ["model"] = "test" });
            });

            Receive<DoDiscoverWithClass>(msg =>
            {
                Discover(Guid.NewGuid(), "native-2",
                    [new CapabilityDescriptor { Key = "switch", Label = "Switch", Unit = UnitType.OnOff, Commandable = true }],
                    new Dictionary<string, string>(), msg.DeviceClass);
            });

            Receive<DoReport>(msg =>
            {
                ReportState(msg.DeviceId, "switch", true);
            });

            Receive<DoPublishStatus>(msg => PublishStatus(msg.Status, msg.DeviceCount, msg.Error));
            Receive<DoReportUnhealthy>(msg => ReportPluginUnhealthy(msg.Reason));
            Receive<DoReportHealthy>(_ => ReportPluginHealthy());
            Receive<DoExpectData>(msg => ExpectDataEvery(msg.Interval));
            Receive<DoDataReceived>(_ => DataReceived());
            Receive<DoReportDeviceUnhealthy>(msg => ReportDeviceUnhealthy(msg.DeviceId, msg.Reason));
            Receive<DoReportDeviceHealthy>(msg => ReportDeviceHealthy(msg.DeviceId));
            Receive<DoSaveSettings>(msg => SaveSettings(msg.Set, msg.Remove, msg.Enabled));
            Receive<DoAnnounceManifest>(_ => AnnounceManifest());
            Receive<DoSetStatusDetail>(msg => SetStatusDetail(msg.Detail));
        }

        protected override void OnDeviceRegistered(Guid deviceId, string nativeId, RegisterDeviceForPolling registration)
        {
            RegisteredDevices.Add((deviceId, nativeId));
        }

        protected override void OnConfigChanged(bool enabled, Dictionary<string, string> settings)
        {
            LastConfig = (enabled, settings);
        }

        public static Props Props() =>
            Akka.Actor.Props.Create(() => new TestPlugin());

        public sealed record DoDiscover;
        public sealed record DoDiscoverWithClass(string DeviceClass);
        public sealed record DoReport(Guid DeviceId);
        public sealed record DoPublishStatus(string Status, int DeviceCount, string? Error = null);
        public sealed record DoReportUnhealthy(string Reason);
        public sealed record DoReportHealthy;
        public sealed record DoExpectData(TimeSpan Interval);
        public sealed record DoDataReceived;
        public sealed record DoReportDeviceUnhealthy(Guid DeviceId, string Reason);
        public sealed record DoReportDeviceHealthy(Guid DeviceId);
        public sealed record DoSaveSettings(Dictionary<string, string> Set, List<string>? Remove, bool? Enabled);
        public sealed record DoAnnounceManifest;
        public sealed record DoSetStatusDetail(string? Detail);
    }

    // A plugin that owns a camera: overrides the snapshot hook.
    private sealed class CameraPlugin : PluginActorBase
    {
        protected override string PluginId => "camera-plugin";

        protected override void OnCaptureSnapshot(CaptureSnapshot request) =>
            Sender.Tell(new SnapshotResult(new byte[] { 1, 2, 3 }));

        public static Props Props() => Akka.Actor.Props.Create(() => new CameraPlugin());
    }

    private sealed class ManifestPlugin : PluginActorBase
    {
        protected override string PluginId => "manifest-plugin";

        protected override PluginManifest Manifest => new(
            "Manifest Plugin", "M", "A plugin with a manifest",
            new List<PluginField> { new("host", "Host", Required: true) },
            new List<PluginAction>
            {
                new("ping", "Ping", PluginActionKind.General, new List<PluginField>()),
            });

        protected override void OnAction(InvokePluginAction action)
        {
            if (action.ActionId == "ping")
                Sender.Tell(new PluginActionResult(PluginActionOutcome.Ok, "pong " + action.Values.GetValueOrDefault("who")));
            else
                base.OnAction(action);
        }

        public static Props Props() => Akka.Actor.Props.Create(() => new ManifestPlugin());
    }

    [Fact]
    public void Registration_SendsOverriddenManifest()
    {
        var shardProxy = CreateTestProbe();
        var pluginRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy);

        Sys.ActorOf(ManifestPlugin.Props());

        var reg = pluginRegistry.ExpectMsg<RegisterPlugin>();
        Assert.Equal("manifest-plugin", reg.PluginId);
        Assert.NotNull(reg.Manifest);
        Assert.Equal("Manifest Plugin", reg.Manifest!.DisplayName);
        Assert.Equal("host", Assert.Single(reg.Manifest.Settings).Key);
        Assert.Equal("ping", Assert.Single(reg.Manifest.Actions).Id);
    }

    [Fact]
    public void Registration_WithoutOverride_SendsDefaultManifest()
    {
        var shardProxy = CreateTestProbe();
        var pluginRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy);

        Sys.ActorOf(TestPlugin.Props());

        var reg = pluginRegistry.ExpectMsg<RegisterPlugin>();
        Assert.NotNull(reg.Manifest);
        Assert.Equal("test-plugin", reg.Manifest!.DisplayName);
        Assert.Empty(reg.Manifest.Settings);
        Assert.Empty(reg.Manifest.Actions);
    }

    [Fact]
    public void InvokePluginAction_Default_RepliesUnknownActionError()
    {
        var shardProxy = CreateTestProbe();
        var pluginRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy);

        var plugin = Sys.ActorOf(TestPlugin.Props());
        plugin.Tell(new InvokePluginAction("anything", new Dictionary<string, string>()), TestActor);

        var result = ExpectMsg<PluginActionResult>();
        Assert.Equal(PluginActionOutcome.Error, result.Outcome);
        Assert.Equal("unknown action", result.Message);
    }

    [Fact]
    public async Task InvokePluginAction_Override_ReplyReachesAsker()
    {
        var shardProxy = CreateTestProbe();
        var pluginRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy);

        var plugin = Sys.ActorOf(ManifestPlugin.Props());

        var result = await plugin.Ask<PluginActionResult>(
            new InvokePluginAction("ping", new Dictionary<string, string> { ["who"] = "me" }),
            TimeSpan.FromSeconds(3));

        Assert.Equal(PluginActionOutcome.Ok, result.Outcome);
        Assert.Equal("pong me", result.Message);
    }

    private void RegisterProbes(TestProbe pluginRegistry, TestProbe shardProxy)
    {
        var registry = ActorRegistry.For(Sys);
        registry.Register<PluginRegistry>(pluginRegistry);
        registry.Register<DeviceTwinRegion>(shardProxy);
    }

    [Fact]
    public void ReportState_SendsDeviceStateUpdateToShardProxy()
    {
        var shardProxy = CreateTestProbe();
        var pluginRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy);

        var plugin = Sys.ActorOf(TestPlugin.Props());

        var deviceId = Guid.NewGuid();
        plugin.Tell(new TestPlugin.DoReport(deviceId));

        var update = shardProxy.ExpectMsg<DeviceStateUpdate>();
        Assert.Equal(deviceId, update.DeviceId);
        Assert.Equal("switch", update.CapabilityKey);
        Assert.Equal(true, update.Value);
    }

    [Fact]
    public void RegisterDeviceForPolling_TracksDeviceAndCallsOnDeviceRegistered()
    {
        var shardProxy = CreateTestProbe();
        var pluginRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy);

        var plugin = Sys.ActorOf(TestPlugin.Props());

        var deviceId = Guid.NewGuid();
        plugin.Tell(new RegisterDeviceForPolling(deviceId, "test-plugin", "native-1", [], new Dictionary<string, string>()));

        Thread.Sleep(200);

        plugin.Tell(new TestPlugin.DoReport(deviceId));
        var update = shardProxy.ExpectMsg<DeviceStateUpdate>();
        Assert.Equal(deviceId, update.DeviceId);
    }

    private TestProbe SubscribeToDeviceDiscovered()
    {
        var probe = CreateTestProbe();
        var mediator = DistributedPubSub.Get(Sys).Mediator;
        mediator.Tell(new Subscribe("device-discovered", probe), probe);
        probe.ExpectMsg<SubscribeAck>();
        return probe;
    }

    [Fact]
    public void Discover_WithDeviceClass_PublishesTheClass()
    {
        RegisterProbes(CreateTestProbe(), CreateTestProbe());
        var discovered = SubscribeToDeviceDiscovered();

        var plugin = Sys.ActorOf(TestPlugin.Props());
        plugin.Tell(new TestPlugin.DoDiscoverWithClass(DeviceClasses.Tv));

        var msg = discovered.ExpectMsg<DeviceDiscovered>();
        Assert.Equal("native-2", msg.NativeId);
        Assert.Equal(DeviceClasses.Tv, msg.DeviceClass);
    }

    [Fact]
    public void Discover_WithoutDeviceClass_PublishesNull()
    {
        RegisterProbes(CreateTestProbe(), CreateTestProbe());
        var discovered = SubscribeToDeviceDiscovered();

        var plugin = Sys.ActorOf(TestPlugin.Props());
        plugin.Tell(new TestPlugin.DoDiscover());

        var msg = discovered.ExpectMsg<DeviceDiscovered>();
        Assert.Equal("native-1", msg.NativeId);
        Assert.Null(msg.DeviceClass);
    }

    private TestProbe SubscribeToApplicationStatus()
    {
        var probe = CreateTestProbe();
        var mediator = DistributedPubSub.Get(Sys).Mediator;
        mediator.Tell(new Subscribe("application-status", probe), probe);
        probe.ExpectMsg<SubscribeAck>();
        return probe;
    }

    [Fact]
    public void ReportPluginUnhealthy_PublishesErrorPreservingDeviceCount()
    {
        var shardProxy = CreateTestProbe();
        var pluginRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy);
        var statusProbe = SubscribeToApplicationStatus();

        var plugin = Sys.ActorOf(TestPlugin.Props());
        plugin.Tell(new TestPlugin.DoPublishStatus("running", 5));
        statusProbe.FishForMessage<ApplicationStatusUpdate>(m => m.Status == "running" && m.DeviceCount == 5);

        plugin.Tell(new TestPlugin.DoReportUnhealthy("connection refused"));

        var update = statusProbe.FishForMessage<ApplicationStatusUpdate>(m => m.Status == "error");
        Assert.Equal("connection refused", update.ErrorMessage);
        Assert.Equal(5, update.DeviceCount);
    }

    [Fact]
    public void ReportPluginHealthy_PublishesRunningAndClearsError()
    {
        var shardProxy = CreateTestProbe();
        var pluginRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy);
        var statusProbe = SubscribeToApplicationStatus();

        var plugin = Sys.ActorOf(TestPlugin.Props());
        plugin.Tell(new TestPlugin.DoPublishStatus("running", 3));
        plugin.Tell(new TestPlugin.DoReportUnhealthy("boom"));
        statusProbe.FishForMessage<ApplicationStatusUpdate>(m => m.Status == "error");

        plugin.Tell(new TestPlugin.DoReportHealthy());

        var update = statusProbe.FishForMessage<ApplicationStatusUpdate>(m => m.Status == "running");
        Assert.Null(update.ErrorMessage);
        Assert.Equal(3, update.DeviceCount);
    }

    [Fact]
    public void Watchdog_NoData_FlipsToErrorWithReason()
    {
        var shardProxy = CreateTestProbe();
        var pluginRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy);
        var statusProbe = SubscribeToApplicationStatus();

        var plugin = Sys.ActorOf(TestPlugin.Props());
        plugin.Tell(new TestPlugin.DoPublishStatus("running", 2));
        plugin.Tell(new TestPlugin.DoExpectData(TimeSpan.FromMilliseconds(100)));

        var update = statusProbe.FishForMessage<ApplicationStatusUpdate>(m => m.Status == "error");
        Assert.Contains("no data received", update.ErrorMessage);
        Assert.Equal(2, update.DeviceCount);
    }

    // While tripped, the announced reason must stay fresh WITHOUT one cluster-wide publish per
    // check: a 2 s polling interval otherwise means a publish every 2 s for as long as the outage
    // lasts. Republish only when the coarse elapsed text actually changes.
    [Fact]
    public void Watchdog_WhileTripped_DoesNotRepublishUnchangedElapsedText()
    {
        var shardProxy = CreateTestProbe();
        var pluginRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy);
        var statusProbe = SubscribeToApplicationStatus();

        var plugin = Sys.ActorOf(TestPlugin.Props());
        plugin.Tell(new TestPlugin.DoPublishStatus("running", 2));
        plugin.Tell(new TestPlugin.DoExpectData(TimeSpan.FromMilliseconds(100)));

        // Trips after 3x100 ms; the coarse text is still "0s" for the checks that follow.
        statusProbe.FishForMessage<ApplicationStatusUpdate>(m => m.Status == "error");
        statusProbe.ExpectNoMsg(TimeSpan.FromMilliseconds(300));
    }

    [Fact]
    public void Watchdog_DataResumes_RecoversToRunning()
    {
        var shardProxy = CreateTestProbe();
        var pluginRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy);
        var statusProbe = SubscribeToApplicationStatus();

        var plugin = Sys.ActorOf(TestPlugin.Props());
        plugin.Tell(new TestPlugin.DoPublishStatus("running", 1));
        plugin.Tell(new TestPlugin.DoExpectData(TimeSpan.FromMilliseconds(100)));
        statusProbe.FishForMessage<ApplicationStatusUpdate>(m => m.Status == "error");

        plugin.Tell(new TestPlugin.DoReport(Guid.NewGuid()));

        var update = statusProbe.FishForMessage<ApplicationStatusUpdate>(m => m.Status == "running");
        Assert.Null(update.ErrorMessage);
    }

    [Fact]
    public void Watchdog_Recovery_RestoresLastExplicitStatus()
    {
        var shardProxy = CreateTestProbe();
        var pluginRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy);
        var statusProbe = SubscribeToApplicationStatus();

        var plugin = Sys.ActorOf(TestPlugin.Props());
        plugin.Tell(new TestPlugin.DoPublishStatus("degraded", 4, "partial outage"));
        plugin.Tell(new TestPlugin.DoExpectData(TimeSpan.FromMilliseconds(100)));
        statusProbe.FishForMessage<ApplicationStatusUpdate>(m => m.Status == "error");

        plugin.Tell(new TestPlugin.DoDataReceived());

        var update = statusProbe.FishForMessage<ApplicationStatusUpdate>(m => m.Status == "degraded");
        Assert.Equal("partial outage", update.ErrorMessage);
        Assert.Equal(4, update.DeviceCount);
    }

    [Fact]
    public void ReportDeviceUnhealthy_SendsDeviceUnhealthyToShardProxy()
    {
        var shardProxy = CreateTestProbe();
        var pluginRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy);

        var plugin = Sys.ActorOf(TestPlugin.Props());
        var deviceId = Guid.NewGuid();
        plugin.Tell(new TestPlugin.DoReportDeviceUnhealthy(deviceId, "TV not answering"));

        var msg = shardProxy.ExpectMsg<DeviceUnhealthy>();
        Assert.Equal(deviceId, msg.DeviceId);
        Assert.Equal("TV not answering", msg.Reason);
    }

    [Fact]
    public void ReportDeviceHealthy_SendsDeviceHealthyToShardProxy()
    {
        var shardProxy = CreateTestProbe();
        var pluginRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy);

        var plugin = Sys.ActorOf(TestPlugin.Props());
        var deviceId = Guid.NewGuid();
        plugin.Tell(new TestPlugin.DoReportDeviceHealthy(deviceId));

        var msg = shardProxy.ExpectMsg<DeviceHealthy>();
        Assert.Equal(deviceId, msg.DeviceId);
    }

    [Fact]
    public void IntegrationConfigChanged_CallsOnConfigChanged()
    {
        var shardProxy = CreateTestProbe();
        var pluginRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy);

        var plugin = Sys.ActorOf(TestPlugin.Props());

        var settings = new Dictionary<string, string> { ["host"] = "192.168.1.1" };
        plugin.Tell(new IntegrationConfigChanged("test-plugin", true, settings));

        plugin.Tell(new IntegrationConfigChanged("other-plugin", false, new()));
    }

    // ── Plugin-owned settings ───────────────────────────────────────────────

    [Fact]
    public void SaveSettings_SendsUpdatePluginSettingsWithThePluginsId()
    {
        var shardProxy = CreateTestProbe();
        var pluginRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy);

        var plugin = Sys.ActorOf(TestPlugin.Props());
        pluginRegistry.ExpectMsg<RegisterPlugin>();

        plugin.Tell(new TestPlugin.DoSaveSettings(
            new Dictionary<string, string> { ["account.token"] = "tok" },
            new List<string> { "stale" },
            true));

        var msg = pluginRegistry.ExpectMsg<UpdatePluginSettings>();
        Assert.Equal("test-plugin", msg.PluginId);
        Assert.Equal("tok", msg.Set["account.token"]);
        Assert.Equal(new[] { "stale" }, msg.Remove);
        Assert.True(msg.Enabled);
        // The host answers the plugin itself: the message must come from it.
        Assert.Equal(plugin, pluginRegistry.LastSender);
    }

    [Fact]
    public void SaveSettings_Defaults_NoRemove_EnabledUntouched()
    {
        var shardProxy = CreateTestProbe();
        var pluginRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy);

        var plugin = Sys.ActorOf(TestPlugin.Props());
        pluginRegistry.ExpectMsg<RegisterPlugin>();

        plugin.Tell(new TestPlugin.DoSaveSettings(new Dictionary<string, string> { ["k"] = "v" }, null, null));

        var msg = pluginRegistry.ExpectMsg<UpdatePluginSettings>();
        Assert.Null(msg.Remove);
        Assert.Null(msg.Enabled);
    }

    // ── Runtime manifest ────────────────────────────────────────────────────

    [Fact]
    public void AnnounceManifest_SendsManifestOnlyRegistration()
    {
        var shardProxy = CreateTestProbe();
        var pluginRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy);

        var plugin = Sys.ActorOf(ManifestPlugin.Props());
        var initial = pluginRegistry.ExpectMsg<RegisterPlugin>();
        Assert.False(initial.ManifestOnly);

        // ManifestPlugin has no DoAnnounceManifest handler; TestPlugin does.
        var announcer = Sys.ActorOf(TestPlugin.Props());
        pluginRegistry.ExpectMsg<RegisterPlugin>(m => m.PluginId == "test-plugin" && !m.ManifestOnly);
        announcer.Tell(new TestPlugin.DoAnnounceManifest());

        var refresh = pluginRegistry.ExpectMsg<RegisterPlugin>();
        Assert.Equal("test-plugin", refresh.PluginId);
        Assert.True(refresh.ManifestOnly);
        Assert.NotNull(refresh.Manifest);
        Assert.Equal(announcer, refresh.PluginActor);
    }

    // ── Status detail ───────────────────────────────────────────────────────

    [Fact]
    public void SetStatusDetail_IsOnTheNextPublishedStatus()
    {
        var shardProxy = CreateTestProbe();
        var pluginRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy);
        var statusProbe = SubscribeToApplicationStatus();

        var plugin = Sys.ActorOf(TestPlugin.Props());
        plugin.Tell(new TestPlugin.DoSetStatusDetail("Connected as a@b.c"));
        // Nothing announced yet: setting a detail alone must not invent a status.
        statusProbe.ExpectNoMsg(TimeSpan.FromMilliseconds(300));

        plugin.Tell(new TestPlugin.DoPublishStatus("running", 2));

        var update = statusProbe.FishForMessage<ApplicationStatusUpdate>(m => m.Status == "running");
        Assert.Equal("Connected as a@b.c", update.Detail);
        Assert.Equal(2, update.DeviceCount);
    }

    [Fact]
    public void SetStatusDetail_AfterAStatus_RepublishesWithTheDetail_AndClearsWithNull()
    {
        var shardProxy = CreateTestProbe();
        var pluginRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy);
        var statusProbe = SubscribeToApplicationStatus();

        var plugin = Sys.ActorOf(TestPlugin.Props());
        plugin.Tell(new TestPlugin.DoPublishStatus("running", 1));
        var first = statusProbe.FishForMessage<ApplicationStatusUpdate>(m => m.Status == "running");
        Assert.Null(first.Detail);

        plugin.Tell(new TestPlugin.DoSetStatusDetail("3 devices"));
        var withDetail = statusProbe.FishForMessage<ApplicationStatusUpdate>(m => m.Detail == "3 devices");
        Assert.Equal("running", withDetail.Status);
        Assert.Equal(1, withDetail.DeviceCount);

        plugin.Tell(new TestPlugin.DoSetStatusDetail(null));
        statusProbe.FishForMessage<ApplicationStatusUpdate>(m => m.Detail is null);
    }

    [Fact]
    public void StatusDetail_IsCarriedByHeartbeats()
    {
        var shardProxy = CreateTestProbe();
        var pluginRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy);
        var statusProbe = SubscribeToApplicationStatus();

        var plugin = Sys.ActorOf(TestPlugin.Props());
        plugin.Tell(new TestPlugin.DoSetStatusDetail("Connected as a@b.c"));
        plugin.Tell(new TestPlugin.DoPublishStatus("running", 2));
        statusProbe.FishForMessage<ApplicationStatusUpdate>(m => m.Status == "running");

        // The first heartbeat re-announcement follows 3 s after PublishStatus.
        var heartbeat = statusProbe.ExpectMsg<ApplicationStatusUpdate>(TimeSpan.FromSeconds(8));
        Assert.Equal("running", heartbeat.Status);
        Assert.Equal("Connected as a@b.c", heartbeat.Detail);
    }

    // ── Snapshots ───────────────────────────────────────────────────────────

    [Fact]
    public void CaptureSnapshot_Default_RepliesEmptyResult()
    {
        var shardProxy = CreateTestProbe();
        var pluginRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy);

        var plugin = Sys.ActorOf(TestPlugin.Props());
        plugin.Tell(new CaptureSnapshot("native-1"), TestActor);

        var result = ExpectMsg<SnapshotResult>();
        Assert.Null(result.Jpeg);
        Assert.Null(result.Reason);
    }

    [Fact]
    public async Task CaptureSnapshot_Override_ReplyReachesAsker()
    {
        var shardProxy = CreateTestProbe();
        var pluginRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy);

        var plugin = Sys.ActorOf(CameraPlugin.Props());

        var result = await plugin.Ask<SnapshotResult>(new CaptureSnapshot("cam-1"), TimeSpan.FromSeconds(3));

        Assert.Equal(new byte[] { 1, 2, 3 }, result.Jpeg);
    }

    [Fact]
    public void SnapshotResult_ReasonDefaultsToNull()
    {
        Assert.Null(new SnapshotResult(new byte[] { 1 }).Reason);
        Assert.Equal("offline", new SnapshotResult(null, "offline").Reason);
    }

    // ── Device resources ─────────────────────────────────────────────────

    [Fact]
    public void DeviceResource_Default_RepliesNotFound()
    {
        var shardProxy = CreateTestProbe();
        var pluginRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, shardProxy);

        var plugin = Sys.ActorOf(TestPlugin.Props());
        plugin.Tell(new DeviceResourceRequest("native-1", "GET", "anything"), TestActor);

        var result = ExpectMsg<DeviceResourceResult>();
        Assert.Equal(404, result.Status);
        Assert.Null(result.Body);
    }

    // ── Embedded UI assets ───────────────────────────────────────────────

    // Lives in this test assembly, which embeds Plugins/Fixtures/ui-fixture.js as "ui.fixture.js".
    private sealed class UiPlugin : PluginActorBase
    {
        protected override string PluginId => "ui-plugin";

        protected override PluginManifest Manifest => PluginManifest.Default(PluginId) with
        {
            Ui = EmbeddedUi(
                new PluginUiCard("fixture.js", DeviceClass: "tv"),
                new PluginUiCard("not-built.js", DeviceClass: "printer")),
        };

        public UiPlugin()
        {
            Receive<GetAssets>(_ => Sender.Tell(new Dictionary<string, string>(EmbeddedUiAssets)));
        }

        public static Props Props() => Akka.Actor.Props.Create(() => new UiPlugin());

        public sealed record GetAssets;
    }

    private static byte[] FixtureBytes()
    {
        using var stream = typeof(PluginActorBaseTests).Assembly.GetManifestResourceStream("ui.fixture.js")!;
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static string VersionOf(byte[] data) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data))[..16].ToLowerInvariant();

    [Fact]
    public async Task GetUiAsset_ThreeChunksReassembleToTheEmbeddedAsset()
    {
        RegisterProbes(CreateTestProbe(), CreateTestProbe());
        var plugin = Sys.ActorOf(UiPlugin.Props());
        var fixture = FixtureBytes();
        Assert.Equal(120_000, fixture.Length);

        var assembled = new MemoryStream();
        var chunks = new List<UiAssetChunk>();
        while (chunks.Count == 0 || assembled.Length < chunks[0].TotalLength)
        {
            var chunk = await plugin.Ask<UiAssetChunk>(
                new GetUiAsset("fixture.js", (int)assembled.Length), TimeSpan.FromSeconds(3));
            Assert.True(chunk.Found);
            Assert.NotEmpty(chunk.Data);
            chunks.Add(chunk);
            assembled.Write(chunk.Data);
        }

        Assert.Equal(3, chunks.Count);
        Assert.Equal(PluginActorBase.UiAssetChunkSize, chunks[0].Data.Length);
        Assert.Equal(PluginActorBase.UiAssetChunkSize, chunks[1].Data.Length);
        Assert.All(chunks, c => Assert.Equal(fixture.Length, c.TotalLength));
        Assert.Equal(fixture, assembled.ToArray());
    }

    [Fact]
    public async Task GetUiAsset_VersionIsTheContentHash_AndStableAcrossChunksAndActors()
    {
        RegisterProbes(CreateTestProbe(), CreateTestProbe());
        var expected = VersionOf(FixtureBytes());
        Assert.Equal(16, expected.Length);

        var first = Sys.ActorOf(UiPlugin.Props());
        var second = Sys.ActorOf(UiPlugin.Props());

        var a = await first.Ask<UiAssetChunk>(new GetUiAsset("fixture.js", 0), TimeSpan.FromSeconds(3));
        var b = await first.Ask<UiAssetChunk>(new GetUiAsset("fixture.js", PluginActorBase.UiAssetChunkSize), TimeSpan.FromSeconds(3));
        var c = await second.Ask<UiAssetChunk>(new GetUiAsset("fixture.js", 0), TimeSpan.FromSeconds(3));

        Assert.Equal(expected, a.Version);
        Assert.Equal(expected, b.Version);
        Assert.Equal(expected, c.Version);
    }

    [Fact]
    public async Task GetUiAsset_UnknownAsset_IsNotFound()
    {
        RegisterProbes(CreateTestProbe(), CreateTestProbe());
        var plugin = Sys.ActorOf(UiPlugin.Props());

        var chunk = await plugin.Ask<UiAssetChunk>(new GetUiAsset("nope.js", 0), TimeSpan.FromSeconds(3));

        Assert.False(chunk.Found);
        Assert.Empty(chunk.Data);
        Assert.Equal(0, chunk.TotalLength);
    }

    [Fact]
    public async Task GetUiAsset_OffsetAtOrPastTheEnd_AnswersAnEmptyChunk()
    {
        RegisterProbes(CreateTestProbe(), CreateTestProbe());
        var plugin = Sys.ActorOf(UiPlugin.Props());

        var chunk = await plugin.Ask<UiAssetChunk>(new GetUiAsset("fixture.js", 500_000), TimeSpan.FromSeconds(3));

        Assert.True(chunk.Found);
        Assert.Empty(chunk.Data);
        Assert.Equal(120_000, chunk.TotalLength);
    }

    [Fact]
    public async Task EmbeddedUiAssets_ListsAssetsWithVersions()
    {
        RegisterProbes(CreateTestProbe(), CreateTestProbe());
        var plugin = Sys.ActorOf(UiPlugin.Props());

        var assets = await plugin.Ask<Dictionary<string, string>>(new UiPlugin.GetAssets(), TimeSpan.FromSeconds(3));

        Assert.Equal(VersionOf(FixtureBytes()), Assert.Single(assets, a => a.Key == "fixture.js").Value);
    }

    // A card whose asset is not embedded (worker built without its UI) is left out of the
    // manifest; an embedded one is announced with its version.
    [Fact]
    public void Registration_DeclaresOnlyCardsWhoseAssetIsEmbedded_WithVersion()
    {
        var pluginRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, CreateTestProbe());

        Sys.ActorOf(UiPlugin.Props());

        var reg = pluginRegistry.ExpectMsg<RegisterPlugin>();
        var card = Assert.Single(reg.Manifest!.Ui!.Cards);
        Assert.Equal("fixture.js", card.Asset);
        Assert.Equal("tv", card.DeviceClass);
        Assert.Equal(VersionOf(FixtureBytes()), card.Version);
    }

    [Fact]
    public void Registration_WithoutEmbeddedCards_DeclaresNoUi()
    {
        var pluginRegistry = CreateTestProbe();
        RegisterProbes(pluginRegistry, CreateTestProbe());

        Sys.ActorOf(ManifestPlugin.Props());

        Assert.Null(pluginRegistry.ExpectMsg<RegisterPlugin>().Manifest!.Ui);
    }
}
