using Akka.Actor;
using Akka.Hosting;
using Akka.TestKit.Xunit2;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using Vidar.Core.Capabilities;
using Vidar.Core.Messages;
using Vidar.Core.Model;
using Vidar.Core.Plugins;
using Vidar.Core.Sharding;
using Vidar.Host.Actors;
using Vidar.Host.Api;
using Vidar.Host.Api.Dto;
using Vidar.Host.Persistence;

namespace Vidar.Host.Tests.Api;

// PUT /api/devices/{id}/settings: exactly the per-device settings the owning plugin declares in
// its manifest can be changed, for any plugin, and a change hands the device back to its plugin.
public sealed class DeviceSettingsTests : TestKit
{
    private readonly IDeviceRepository _deviceRepo = Substitute.For<IDeviceRepository>();
    private readonly IPluginManifestRepository _manifests = Substitute.For<IPluginManifestRepository>();
    private readonly DevicesController _sut;
    private readonly DeviceConfiguration _device;

    public DeviceSettingsTests()
    {
        _device = new DeviceConfiguration
        {
            Id = Guid.NewGuid(), Name = "Plug", CommunicationType = "some-plugin", NativeId = "AABBCC",
            Capabilities = [new CapabilityDescriptor { Key = "switch", Label = "Switch", Unit = UnitType.OnOff, Commandable = true }],
            Settings = new Dictionary<string, string> { ["host"] = "10.0.0.5", ["generation"] = "2", ["secretKey"] = "s3" },
        };
        _deviceRepo.GetByIdAsync(_device.Id).Returns(_device);

        _manifests.GetByIdAsync("some-plugin").Returns(new PluginManifest(
            "Some Plugin", "", "", new List<PluginField>(), new List<PluginAction>(),
            DeviceSettings: new List<PluginField> { new("host", "Host / IP") }));

        var registry = Substitute.For<IRequiredActor<PluginRegistry>>();
        registry.GetAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(TestActor));

        _sut = new DevicesController(
            _deviceRepo,
            Substitute.For<IDeviceStateRepository>(),
            Substitute.For<IRoomRepository>(),
            Substitute.For<IGroupRepository>(),
            Substitute.For<IHistoryRepository>(),
            Substitute.For<IRequiredActor<DeviceTwinRegion>>(),
            registry,
            Substitute.For<IRequiredActor<ApplicationStatusActor>>(),
            _manifests,
            Substitute.For<Microsoft.Extensions.Logging.ILogger<DevicesController>>(),
            new CommandValidationOptions(CommandValidationMode.Enforce));
    }

    private static UpdateDeviceSettingsRequest Request(params (string Key, string Value)[] values) =>
        new(values.ToDictionary(v => v.Key, v => v.Value));

    [Fact]
    public async Task DeclaredKey_IsStored_AndDeviceIsReRegisteredWithItsPlugin()
    {
        var result = await _sut.UpdateSettings(_device.Id, Request(("host", " 10.0.0.99 ")));

        Assert.IsType<NoContentResult>(result);
        Assert.Equal("10.0.0.99", _device.Settings["host"]);
        await _deviceRepo.Received(1).UpdateAsync(_device);

        var routed = ExpectMsg<RouteToPlugin>();
        Assert.Equal("some-plugin", routed.PluginId);
        var reg = Assert.IsType<RegisterDeviceForPolling>(routed.Message);
        Assert.Equal(_device.Id, reg.DeviceId);
        Assert.Equal("AABBCC", reg.NativeId);
        Assert.Equal("10.0.0.99", reg.Settings["host"]);
        Assert.Equal("2", reg.Settings["generation"]);      // everything else rides along untouched
        Assert.Single(reg.Capabilities);
    }

    [Fact]
    public async Task UndeclaredKey_Returns400_AndNothingIsStoredOrSent()
    {
        var result = await _sut.UpdateSettings(_device.Id, Request(("host", "10.0.0.99"), ("secretKey", "hacked")));

        var bad = Assert.IsType<BadRequestObjectResult>(result);
        Assert.Contains("secretKey", System.Text.Json.JsonSerializer.Serialize(bad.Value));
        Assert.Equal("10.0.0.5", _device.Settings["host"]);
        Assert.Equal("s3", _device.Settings["secretKey"]);
        await _deviceRepo.DidNotReceiveWithAnyArgs().UpdateAsync(default!);
        ExpectNoMsg(TimeSpan.FromMilliseconds(200));
    }

    [Fact]
    public async Task PluginDeclaringNoDeviceSettings_RejectsEveryKey()
    {
        _manifests.GetByIdAsync("some-plugin").Returns(new PluginManifest(
            "Some Plugin", "", "", new List<PluginField>(), new List<PluginAction>()));

        var result = await _sut.UpdateSettings(_device.Id, Request(("host", "10.0.0.99")));

        Assert.IsType<BadRequestObjectResult>(result);
        await _deviceRepo.DidNotReceiveWithAnyArgs().UpdateAsync(default!);
        ExpectNoMsg(TimeSpan.FromMilliseconds(200));
    }

    [Fact]
    public async Task UnchangedValue_StoresAndSendsNothing()
    {
        var result = await _sut.UpdateSettings(_device.Id, Request(("host", "10.0.0.5")));

        Assert.IsType<NoContentResult>(result);
        await _deviceRepo.DidNotReceiveWithAnyArgs().UpdateAsync(default!);
        ExpectNoMsg(TimeSpan.FromMilliseconds(200));
    }

    [Fact]
    public async Task UnknownDevice_Returns404()
    {
        Assert.IsType<NotFoundResult>(await _sut.UpdateSettings(Guid.NewGuid(), Request(("host", "x"))));
    }
}
