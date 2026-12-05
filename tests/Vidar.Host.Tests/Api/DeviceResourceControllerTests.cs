using Akka.Actor;
using Akka.Hosting;
using Akka.TestKit.Xunit2;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using Vidar.Core.Messages;
using Vidar.Core.Model;
using Vidar.Core.Plugins;
using Vidar.Host.Actors;
using Vidar.Host.Api;
using Vidar.Host.Persistence;

namespace Vidar.Host.Tests.Api;

// The host relays a device resource request to whichever plugin owns the device and passes the
// answer on; it knows neither the plugin nor the resource.
public sealed class DeviceResourceControllerTests : TestKit
{
    private sealed class FakeRegistry : ReceiveActor
    {
        public FakeRegistry(IActorRef recorder, DeviceResourceResult? reply)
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

    private DeviceResourceController CreateSut(DeviceResourceResult? reply, string pluginId = "a-plugin-the-host-never-heard-of")
    {
        _deviceRepo.GetByIdAsync(_deviceId).Returns(new DeviceConfiguration
        {
            Id = _deviceId, Name = "Thing", CommunicationType = pluginId, NativeId = "thing-1", Capabilities = [],
        });
        var registry = Sys.ActorOf(Props.Create(() => new FakeRegistry(TestActor, reply)));
        var provider = Substitute.For<IRequiredActor<PluginRegistry>>();
        provider.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(registry));
        return new DeviceResourceController(_deviceRepo, provider)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
    }

    [Fact]
    public async Task UnknownDevice_Returns404_WithoutAskingAnyPlugin()
    {
        var sut = CreateSut(new DeviceResourceResult(200, new byte[] { 1 }));

        Assert.IsType<NotFoundResult>(await sut.Get(Guid.NewGuid(), "x"));
        ExpectNoMsg(TimeSpan.FromMilliseconds(200));
    }

    [Fact]
    public async Task Get_RelaysToTheOwningPlugin_AndReturnsItsContent()
    {
        var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 };
        var sut = CreateSut(new DeviceResourceResult(200, jpeg, "image/jpeg", MaxAgeSeconds: 600));

        var result = await sut.Get(_deviceId, "pictures/a b/1");

        var content = Assert.IsType<DeviceResourceContent>(result);
        Assert.Equal(200, content.Status);
        Assert.Equal("image/jpeg", content.ContentType);
        Assert.Equal(jpeg, content.Body);
        Assert.Equal("private, max-age=600", sut.Response.Headers.CacheControl.ToString());

        var routed = ExpectMsg<RouteToPlugin>();
        Assert.Equal("a-plugin-the-host-never-heard-of", routed.PluginId);
        var request = Assert.IsType<DeviceResourceRequest>(routed.Message);
        Assert.Equal(("thing-1", "GET", "pictures/a b/1"), (request.NativeId, request.Method, request.Path));
        Assert.Null(request.Body);
    }

    [Fact]
    public async Task Post_RelaysBodyAndContentType_AndPassesThePluginsStatusOn()
    {
        var sut = CreateSut(DeviceResourceResult.Json("{\"id\":\"n1\"}", 201));
        var body = new byte[] { 1, 2, 3, 4 };
        sut.Request.Body = new MemoryStream(body);
        sut.Request.ContentType = "image/png";

        var result = await sut.Post(_deviceId, "pictures");

        var content = Assert.IsType<DeviceResourceContent>(result);
        Assert.Equal(201, content.Status);
        Assert.Equal("application/json", content.ContentType);
        Assert.Equal("no-store", sut.Response.Headers.CacheControl.ToString());

        var request = Assert.IsType<DeviceResourceRequest>(ExpectMsg<RouteToPlugin>().Message);
        Assert.Equal(("POST", "pictures", "image/png"), (request.Method, request.Path, request.ContentType));
        Assert.Equal(body, request.Body);
    }

    [Fact]
    public async Task Post_BodyOverTheLimit_Returns413_WithoutAskingThePlugin()
    {
        var sut = CreateSut(new DeviceResourceResult(201));
        sut.Request.Body = new MemoryStream(new byte[DeviceResourceController.MaxBodyBytes + 1]);

        var result = await sut.Post(_deviceId, "pictures");

        Assert.Equal(413, Assert.IsType<ObjectResult>(result).StatusCode);
        ExpectNoMsg(TimeSpan.FromMilliseconds(200));
    }

    [Fact]
    public async Task Delete_NoContent_Returns204()
    {
        var sut = CreateSut(new DeviceResourceResult(204));

        var result = await sut.Delete(_deviceId, "pictures/n1");

        Assert.Equal(204, Assert.IsType<StatusCodeResult>(result).StatusCode);
        Assert.Equal("DELETE", Assert.IsType<DeviceResourceRequest>(ExpectMsg<RouteToPlugin>().Message).Method);
    }

    [Fact]
    public async Task PluginError_ReturnsItsStatusAndMessage_NeverCached()
    {
        var sut = CreateSut(new DeviceResourceResult(403, Message: "Not yours to delete", MaxAgeSeconds: 600));

        var result = await sut.Delete(_deviceId, "pictures/n1");

        var status = Assert.IsType<ObjectResult>(result);
        Assert.Equal(403, status.StatusCode);
        Assert.Equal("Not yours to delete", status.Value);
        Assert.Equal("no-store", sut.Response.Headers.CacheControl.ToString());
    }

    [Fact]
    public async Task StatusThatIsNoHttpStatus_Becomes502()
    {
        var sut = CreateSut(new DeviceResourceResult(0, Message: "odd"));

        Assert.Equal(502, Assert.IsType<ObjectResult>(await sut.Get(_deviceId, "x")).StatusCode);
    }

    [Fact]
    public async Task PluginDoesNotAnswer_Returns504()
    {
        var sut = CreateSut(reply: null);
        sut.ResourceTimeout = TimeSpan.FromMilliseconds(300);

        Assert.Equal(504, Assert.IsType<ObjectResult>(await sut.Get(_deviceId, "x")).StatusCode);
    }

    // A resource asked of a plugin that is not registered is answered at once.
    [Fact]
    public async Task Registry_UnregisteredPlugin_Answers503()
    {
        var registry = Sys.ActorOf(PluginRegistryActor.Props(
            Substitute.For<IDeviceRepository>(), Substitute.For<IApplicationConfigRepository>(),
            Substitute.For<IPluginManifestRepository>()));

        var reply = await registry.Ask<DeviceResourceResult>(
            new RouteToPlugin("gone", new DeviceResourceRequest("thing-1", "GET", "x")), TimeSpan.FromSeconds(3));

        Assert.Equal(503, reply.Status);
    }
}
