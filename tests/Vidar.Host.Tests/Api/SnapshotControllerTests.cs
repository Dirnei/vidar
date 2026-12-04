using Akka.Actor;
using Akka.Hosting;
using Akka.TestKit.Xunit2;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using Vidar.Core.Messages;
using Vidar.Core.Model;
using Vidar.Core.Plugins;
using Vidar.Host.Api;
using Vidar.Host.Persistence;

namespace Vidar.Host.Tests.Api;

// The host asks whichever plugin owns the device for a snapshot and only relays the answer.
public sealed class SnapshotControllerTests : TestKit
{
    // Stands in for the plugin registry: records what was routed and answers like the owning
    // plugin would (or stays silent, to exercise the timeout).
    private sealed class FakeRegistry : ReceiveActor
    {
        public FakeRegistry(IActorRef recorder, SnapshotResult? reply)
        {
            Receive<RouteToPlugin>(msg =>
            {
                recorder.Tell(msg);
                if (reply is not null) Sender.Tell(reply);
            });
        }
    }

    private readonly IDeviceRepository _deviceRepo = Substitute.For<IDeviceRepository>();
    private readonly Guid _deviceId = Guid.NewGuid();

    private SnapshotController CreateSut(SnapshotResult? reply, string pluginId = "some-camera-plugin")
    {
        _deviceRepo.GetByIdAsync(_deviceId).Returns(new DeviceConfiguration
        {
            Id = _deviceId, Name = "Cam", CommunicationType = pluginId, NativeId = "cam-1", Capabilities = [],
        });
        var registry = Sys.ActorOf(Props.Create(() => new FakeRegistry(TestActor, reply)));
        var provider = Substitute.For<IRequiredActor<PluginRegistry>>();
        provider.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(registry));
        return new SnapshotController(_deviceRepo, provider);
    }

    [Fact]
    public async Task UnknownDevice_Returns404()
    {
        var sut = CreateSut(new SnapshotResult(new byte[] { 1 }));

        Assert.IsType<NotFoundResult>(await sut.GetSnapshot(Guid.NewGuid()));
        ExpectNoMsg(TimeSpan.FromMilliseconds(200));
    }

    [Theory]
    [InlineData("bambu")]
    [InlineData("unifi")]
    [InlineData("a-plugin-the-host-never-heard-of")]
    public async Task Image_Returns200Jpeg_AskingTheOwningPlugin(string pluginId)
    {
        var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 };
        var sut = CreateSut(new SnapshotResult(jpeg), pluginId);

        var result = await sut.GetSnapshot(_deviceId);

        var file = Assert.IsType<FileContentResult>(result);
        Assert.Equal("image/jpeg", file.ContentType);
        Assert.Equal(jpeg, file.FileContents);

        var routed = ExpectMsg<RouteToPlugin>();
        Assert.Equal(pluginId, routed.PluginId);
        Assert.Equal("cam-1", Assert.IsType<CaptureSnapshot>(routed.Message).NativeId);
    }

    [Fact]
    public async Task EmptyResultWithReason_Returns503WithThatReason()
    {
        var sut = CreateSut(new SnapshotResult(null, "Camera is switched off"));

        var result = await sut.GetSnapshot(_deviceId);

        var status = Assert.IsType<ObjectResult>(result);
        Assert.Equal(503, status.StatusCode);
        Assert.Equal("Camera is switched off", status.Value);
    }

    [Fact]
    public async Task EmptyResultWithoutReason_Returns503WithGenericText()
    {
        var sut = CreateSut(new SnapshotResult(Array.Empty<byte>()));

        var result = await sut.GetSnapshot(_deviceId);

        var status = Assert.IsType<ObjectResult>(result);
        Assert.Equal(503, status.StatusCode);
        Assert.Equal("No snapshot available", status.Value);
    }

    [Fact]
    public async Task PluginDoesNotAnswer_Returns504()
    {
        var sut = CreateSut(reply: null);
        sut.SnapshotTimeout = TimeSpan.FromMilliseconds(300);

        var result = await sut.GetSnapshot(_deviceId);

        Assert.Equal(504, Assert.IsType<ObjectResult>(result).StatusCode);
    }

    [Fact]
    public void SnapshotTimeout_DefaultsTo20Seconds()
    {
        Assert.Equal(TimeSpan.FromSeconds(20), CreateSut(null).SnapshotTimeout);
    }
}
