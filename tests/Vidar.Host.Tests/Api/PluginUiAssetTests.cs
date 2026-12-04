using Akka.Actor;
using Akka.Hosting;
using Akka.TestKit.Xunit2;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Vidar.Core.Messages;
using Vidar.Core.Plugins;
using Vidar.Host.Api;
using Vidar.Host.Persistence;

namespace Vidar.Host.Tests.Api;

public sealed class PluginUiAssetTests : TestKit
{
    private const int ChunkSize = 48 * 1024;

    // Stands in for the plugin registry with one plugin behind it: records every routed request
    // and answers GetUiAsset from `content` in chunks. A null content means "plugin not there"
    // (the registry's own not-found answer); `silent` means nobody answers at all.
    private sealed class FakeRegistry : ReceiveActor
    {
        public FakeRegistry(IActorRef recorder, byte[]? content, bool silent, int? claimedLength)
        {
            Receive<RouteToPlugin>(msg =>
            {
                recorder.Tell(msg);
                if (silent || msg.Message is not GetUiAsset get) return;
                if (content is null)
                {
                    Sender.Tell(new UiAssetChunk(get.Asset, Array.Empty<byte>(), 0, "", false));
                    return;
                }
                var length = Math.Min(ChunkSize, content.Length - get.Offset);
                Sender.Tell(new UiAssetChunk(get.Asset, content.AsSpan(get.Offset, length).ToArray(),
                    claimedLength ?? content.Length, PluginUiAssetCache.VersionOf(content), true));
            });
        }
    }

    private sealed class RecordingLogger : ILogger<PluginUiAssetController>
    {
        public readonly List<(LogLevel Level, string Message)> Entries = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Entries.Add((logLevel, formatter(state, exception)));
    }

    private static readonly byte[] Card = MakeContent(120_000);
    private static readonly string CardVersion = PluginUiAssetCache.VersionOf(Card);

    private readonly IPluginManifestRepository _manifests = Substitute.For<IPluginManifestRepository>();
    private readonly PluginUiAssetCache _cache = new();
    private readonly RecordingLogger _logger = new();

    public PluginUiAssetTests()
    {
        _manifests.GetByIdAsync("tv-plugin").Returns(new PluginManifest(
            "TV", "T", "", new List<PluginField>(), new List<PluginAction>(),
            Ui: new PluginUi(new List<PluginUiCard> { new("card.js", DeviceClass: "tv", Version: CardVersion) })));
        _manifests.GetByIdAsync("plain-plugin").Returns(PluginManifest.Default("plain-plugin"));
    }

    private static byte[] MakeContent(int length)
    {
        var content = new byte[length];
        for (var i = 0; i < length; i++) content[i] = (byte)(i * 31 % 251);
        return content;
    }

    private PluginUiAssetController CreateSut(byte[]? content, bool silent = false, int? claimedLength = null)
    {
        var registry = Sys.ActorOf(Props.Create(() => new FakeRegistry(TestActor, content, silent, claimedLength)));
        var provider = Substitute.For<IRequiredActor<PluginRegistry>>();
        provider.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(registry));
        return new PluginUiAssetController(_manifests, provider, _cache, _logger)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
    }

    private static void AssertStatus(int expected, IActionResult result) =>
        Assert.Equal(expected, Assert.IsAssignableFrom<IStatusCodeActionResult>(result).StatusCode);

    [Fact]
    public async Task UndeclaredAsset_Returns404_WithoutContactingThePlugin()
    {
        var sut = CreateSut(Card);

        Assert.IsType<NotFoundResult>(await sut.GetAsset("tv-plugin", CardVersion, "other.js"));
        Assert.IsType<NotFoundResult>(await sut.GetAsset("plain-plugin", CardVersion, "card.js"));
        Assert.IsType<NotFoundResult>(await sut.GetAsset("unknown-plugin", CardVersion, "card.js"));
        ExpectNoMsg(TimeSpan.FromMilliseconds(200));
    }

    [Fact]
    public async Task DeclaredAsset_IsAssembledFromChunks_AndServedAsAnImmutableScript()
    {
        var sut = CreateSut(Card);

        var file = Assert.IsType<FileContentResult>(await sut.GetAsset("tv-plugin", CardVersion, "card.js"));

        Assert.Equal("text/javascript", file.ContentType);
        Assert.Equal(Card, file.FileContents);
        Assert.Equal("public, max-age=31536000, immutable", sut.Response.Headers.CacheControl.ToString());

        // Three chunk requests, each for the declared asset at the next offset, routed by plugin id.
        foreach (var offset in new[] { 0, ChunkSize, 2 * ChunkSize })
        {
            var routed = ExpectMsg<RouteToPlugin>();
            Assert.Equal("tv-plugin", routed.PluginId);
            Assert.Equal(new GetUiAsset("card.js", offset), routed.Message);
        }
        ExpectNoMsg(TimeSpan.FromMilliseconds(200));
    }

    [Fact]
    public async Task SecondRequest_IsServedFromTheCache_WithoutAskingThePluginAgain()
    {
        Assert.IsType<FileContentResult>(await CreateSut(Card).GetAsset("tv-plugin", CardVersion, "card.js"));
        ReceiveN(3);

        // Another request, now with the plugin gone: still served, and nobody is asked.
        var sut = CreateSut(content: null);
        var file = Assert.IsType<FileContentResult>(await sut.GetAsset("tv-plugin", CardVersion, "card.js"));

        Assert.Equal(Card, file.FileContents);
        Assert.Equal("public, max-age=31536000, immutable", sut.Response.Headers.CacheControl.ToString());
        ExpectNoMsg(TimeSpan.FromMilliseconds(200));
    }

    [Fact]
    public async Task AssetOverTwoMegabytes_Returns503_AndLogsAWarningNamingPluginAndAsset()
    {
        var sut = CreateSut(Card, claimedLength: PluginUiAssetController.MaxAssetBytes + 1);

        AssertStatus(503, await sut.GetAsset("tv-plugin", CardVersion, "card.js"));

        var warning = Assert.Single(_logger.Entries, e => e.Level == LogLevel.Warning);
        Assert.Contains("tv-plugin", warning.Message);
        Assert.Contains("card.js", warning.Message);
        // Refused after the first chunk: the rest is never pulled.
        ExpectMsg<RouteToPlugin>();
        ExpectNoMsg(TimeSpan.FromMilliseconds(200));
    }

    [Fact]
    public async Task AssetOfExactlyTheLimit_IsAccepted()
    {
        var big = MakeContent(PluginUiAssetController.MaxAssetBytes);
        _manifests.GetByIdAsync("big-plugin").Returns(new PluginManifest(
            "Big", "B", "", new List<PluginField>(), new List<PluginAction>(),
            Ui: new PluginUi(new List<PluginUiCard> { new("card.js", Version: PluginUiAssetCache.VersionOf(big)) })));

        var file = Assert.IsType<FileContentResult>(
            await CreateSut(big).GetAsset("big-plugin", PluginUiAssetCache.VersionOf(big), "card.js"));

        Assert.Equal(big, file.FileContents);
    }

    [Fact]
    public async Task VersionOtherThanThePluginsContent_Returns404()
    {
        var sut = CreateSut(Card);

        Assert.IsType<NotFoundResult>(await sut.GetAsset("tv-plugin", "0000000000000000", "card.js"));

        // What was pulled is kept under its real version, so the current address needs no new fetch.
        ReceiveN(3);
        Assert.IsType<FileContentResult>(await sut.GetAsset("tv-plugin", CardVersion, "card.js"));
        ExpectNoMsg(TimeSpan.FromMilliseconds(200));
    }

    [Fact]
    public async Task PluginUnavailable_Returns503()
    {
        var sut = CreateSut(content: null);

        AssertStatus(503, await sut.GetAsset("tv-plugin", CardVersion, "card.js"));
    }

    [Fact]
    public async Task PluginNotAnswering_Returns503AfterTheTimeout()
    {
        var sut = CreateSut(Card, silent: true);
        sut.ChunkTimeout = TimeSpan.FromMilliseconds(200);

        AssertStatus(503, await sut.GetAsset("tv-plugin", CardVersion, "card.js"));
    }
}
