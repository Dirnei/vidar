using System.Text.Json;
using Akka.Actor;
using Akka.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Vidar.Core.Capabilities;
using Vidar.Core.Messages;
using Vidar.Core.Model;
using Vidar.Core.Plugins;
using Vidar.Core.Sharding;
using Vidar.Core.Wire;
using Vidar.Host.Actors;
using Vidar.Host.Api;
using Vidar.Host.Api.Dto;
using Vidar.Host.Persistence;
using Vidar.Host.Tests.Persistence;

namespace Vidar.Host.Tests.Api;

internal sealed class CapturingLogger<T> : ILogger<T>
{
    public List<(LogLevel Level, string Message)> Entries { get; } = new();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter) =>
        Entries.Add((logLevel, formatter(state, exception)));
}

/// <summary>Records what a controller tells the device-twin region.</summary>
internal sealed class RegionRecorder
{
    public IActorRef ActorRef { get; } = Substitute.For<IActorRef>();
    public IRequiredActor<DeviceTwinRegion> Provider { get; } = Substitute.For<IRequiredActor<DeviceTwinRegion>>();

    public RegionRecorder() => Provider.ActorRef.Returns(ActorRef);

    public List<DeviceCommand> Commands => ActorRef.ReceivedCalls()
        .Where(c => c.GetMethodInfo().Name == nameof(IActorRef.Tell))
        .Select(c => c.GetArguments()[0])
        .OfType<DeviceCommand>()
        .ToList();

    public bool ToldAnything => ActorRef.ReceivedCalls().Any();
}

internal static class TestDevices
{
    public static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    public static DeviceConfiguration Device(string name, Guid? roomId = null, string? deviceClass = null,
        params CapabilityDescriptor[] caps) => new()
    {
        Id = Guid.NewGuid(), Name = name, RoomId = roomId ?? Guid.Empty, CommunicationType = "test", NativeId = name,
        Capabilities = CapabilityUpgrade.UpgradeAll(caps), DeviceClass = deviceClass,
    };

    public static CapabilityDescriptor Cap(string key, UnitType unit, bool commandable = false,
        double? min = null, double? max = null) =>
        new() { Key = key, Label = key, Unit = unit, Commandable = commandable, Min = min, Max = max };

    public static CapabilityDescriptor DimmableLight() => Cap("light", UnitType.OnOff, true);

    public static CapabilityDescriptor OnOffLight() => new()
    {
        Key = "light", Label = "Light", Unit = UnitType.OnOff, Commandable = true,
        Fields = new List<CapabilityField>
        {
            new() { Key = "on", Label = "On", Kind = ValueKind.Boolean, Commandable = true },
        },
    };
}

public sealed class DevicesControllerCommandTests
{
    private readonly RegionRecorder _region = new();
    private readonly CapturingLogger<DevicesController> _logger = new();
    private readonly DeviceConfiguration _device = TestDevices.Device("Lamp", null, null,
        TestDevices.Cap("switch", UnitType.OnOff, true),
        TestDevices.Cap("cover", UnitType.Percent, true, 0, 100),
        TestDevices.Cap("temperature", UnitType.Celsius),
        TestDevices.Cap("dock", UnitType.Action, true),
        TestDevices.DimmableLight());

    private DevicesController Controller(CommandValidationMode mode = CommandValidationMode.Enforce) => new(
        new InMemoryDeviceRepository(_device),
        Substitute.For<IDeviceStateRepository>(),
        Substitute.For<IRoomRepository>(),
        Substitute.For<IGroupRepository>(),
        Substitute.For<IHistoryRepository>(),
        _region.Provider,
        Substitute.For<IRequiredActor<PluginRegistry>>(),
        Substitute.For<IRequiredActor<ApplicationStatusActor>>(),
        Substitute.For<IPluginManifestRepository>(),
        _logger,
        new CommandValidationOptions(mode));

    private Task<IActionResult> Send(DevicesController controller, string key, string json) =>
        controller.SendCommand(_device.Id, new DeviceCommandRequest(key, TestDevices.Json(json)));

    [Fact]
    public async Task AcceptedScalar_IsForwardedAsAPrimitive()
    {
        var result = await Send(Controller(), "switch", "true");

        Assert.IsType<AcceptedResult>(result);
        var command = Assert.Single(_region.Commands);
        Assert.Equal(_device.Id, command.DeviceId);
        Assert.Equal("switch", command.CapabilityKey);
        Assert.Equal(true, command.Value);
    }

    [Fact]
    public async Task AcceptedNumbers_AreForwardedAsDoubles_AsBefore()
    {
        var controller = Controller();

        await Send(controller, "cover", "40");
        await Send(controller, "cover", "40.5");

        // Integers were always doubles on the wire; on the typed wire both are plain numbers.
        Assert.All(_region.Commands, c => Assert.Equal(CapabilityValueKind.Number, c.Value.Kind));
        Assert.Equal(new object?[] { 40.0, 40.5 }, _region.Commands.Select(c => c.Value.ToObject()).ToArray());
    }

    [Fact]
    public async Task AcceptedComposite_IsForwardedAsAFlatDictionary()
    {
        var result = await Send(Controller(), "light", """{"on":true,"brightness":40}""");

        Assert.IsType<AcceptedResult>(result);
        var command = Assert.Single(_region.Commands);
        Assert.Equal(CapabilityValueKind.Object, command.Value.Kind);
        var value = Assert.IsType<Dictionary<string, object>>(command.Value.ToObject());
        Assert.Equal(true, value["on"]);
        Assert.Equal(40.0, value["brightness"]);
        Assert.Equal(2, value.Count);
    }

    [Fact]
    public async Task Trigger_WithoutAValue_IsForwardedAsTrue()
    {
        var result = await Controller().SendCommand(_device.Id, new DeviceCommandRequest("dock", null));

        Assert.IsType<AcceptedResult>(result);
        Assert.Equal(true, Assert.Single(_region.Commands).Value);
    }

    [Theory]
    [InlineData("nope", "true", CommandValidator.UnknownCapability)]
    [InlineData("temperature", "21", CommandValidator.NotCommandable)]
    [InlineData("switch", "\"on\"", CommandValidator.WrongType)]
    [InlineData("cover", "150", CommandValidator.OutOfRange)]
    [InlineData("light", "true", CommandValidator.WrongType)]
    [InlineData("light", "40", CommandValidator.WrongType)]
    [InlineData("light", "\"{\\\"color_temp\\\":300}\"", CommandValidator.WrongType)]
    [InlineData("light", "{\"color_temp\":300}", CommandValidator.UnknownField)]
    [InlineData("light", "{}", CommandValidator.EmptyComposite)]
    [InlineData("light", "{\"brightness\":101}", CommandValidator.OutOfRange)]
    [InlineData("light", "{\"color\":{\"hue\":10,\"saturation\":20}}", CommandValidator.UnknownField)]
    public async Task Rejection_Returns400WithTheReason_AndTellsTheRegionNothing(string key, string json, string code)
    {
        var result = await Send(Controller(), key, json);

        var bad = Assert.IsType<BadRequestObjectResult>(result);
        var body = Assert.IsType<CommandRejectedResponse>(bad.Value);
        Assert.Equal(code, body.Code);
        Assert.Equal(key, body.CapabilityKey);
        Assert.False(string.IsNullOrWhiteSpace(body.Message));
        Assert.False(_region.ToldAnything);
    }

    [Fact]
    public async Task RejectionBody_SerializesAsCodeMessageCapabilityKey()
    {
        var bad = Assert.IsType<BadRequestObjectResult>(await Send(Controller(), "cover", "150"));

        var json = JsonSerializer.Serialize(bad.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("out_of_range", doc.RootElement.GetProperty("code").GetString());
        Assert.Equal("cover", doc.RootElement.GetProperty("capabilityKey").GetString());
        Assert.Contains("between 0 and 100", doc.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task UnknownDevice_Returns404()
    {
        var result = await Controller().SendCommand(Guid.NewGuid(), new DeviceCommandRequest("switch", TestDevices.Json("true")));

        Assert.IsType<NotFoundResult>(result);
        Assert.False(_region.ToldAnything);
    }

    [Fact]
    public async Task WarnMode_ForwardsTheOriginalValue_AndLogsTheViolation()
    {
        var result = await Send(Controller(CommandValidationMode.Warn), "cover", "150");

        Assert.IsType<AcceptedResult>(result);
        Assert.Equal(150.0, Assert.Single(_region.Commands).Value);

        var warning = Assert.Single(_logger.Entries, e => e.Level == LogLevel.Warning).Message;
        Assert.Contains(_device.Id.ToString(), warning);
        Assert.Contains("cover", warning);
        Assert.Contains("out_of_range", warning);
        Assert.Contains("between 0 and 100", warning);
    }

    [Fact]
    public async Task WarnMode_ForwardsABareScalarToAComposite_Unchanged()
    {
        var result = await Send(Controller(CommandValidationMode.Warn), "light", "true");

        Assert.IsType<AcceptedResult>(result);
        Assert.Equal(true, Assert.Single(_region.Commands).Value);
        Assert.Single(_logger.Entries, e => e.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task WarnMode_DoesNotLogAWarning_ForAValidCommand()
    {
        await Send(Controller(CommandValidationMode.Warn), "cover", "50");

        Assert.DoesNotContain(_logger.Entries, e => e.Level == LogLevel.Warning);
    }

    [Theory]
    [InlineData(null, CommandValidationMode.Enforce)]
    [InlineData("", CommandValidationMode.Enforce)]
    [InlineData("enforce", CommandValidationMode.Enforce)]
    [InlineData("nonsense", CommandValidationMode.Enforce)]
    [InlineData("warn", CommandValidationMode.Warn)]
    [InlineData(" WARN ", CommandValidationMode.Warn)]
    public void ValidationMode_DefaultsToEnforce(string? raw, CommandValidationMode expected)
    {
        Assert.Equal(expected, CommandValidationOptions.Parse(raw).Mode);
    }
}

public sealed class DevicesControllerFilterTests
{
    private static readonly Guid Kitchen = Guid.NewGuid();
    private static readonly Guid Hall = Guid.NewGuid();

    private readonly DeviceConfiguration _kitchenLight = TestDevices.Device("kitchen-light", Kitchen, null, TestDevices.DimmableLight());
    private readonly DeviceConfiguration _kitchenPlug = TestDevices.Device("kitchen-plug", Kitchen, null,
        TestDevices.Cap("switch", UnitType.OnOff, true), TestDevices.Cap("power", UnitType.Watts));
    private readonly DeviceConfiguration _hallLight = TestDevices.Device("hall-light", Hall, null, TestDevices.DimmableLight());
    // A ceiling fan with a light: has a `light` capability but is declared a fan.
    private readonly DeviceConfiguration _hallFan = TestDevices.Device("hall-fan", Hall, DeviceClasses.Fan,
        TestDevices.Cap("fan", UnitType.OnOff, true), TestDevices.DimmableLight());

    private async Task<List<string>> Names(string? capabilityType = null, string? deviceClass = null, Guid? roomId = null)
    {
        var controller = new DevicesController(
            new InMemoryDeviceRepository(_kitchenLight, _kitchenPlug, _hallLight, _hallFan),
            StateRepo(),
            RoomRepo(),
            GroupRepo(),
            Substitute.For<IHistoryRepository>(),
            Substitute.For<IRequiredActor<DeviceTwinRegion>>(),
            Substitute.For<IRequiredActor<PluginRegistry>>(),
            Substitute.For<IRequiredActor<ApplicationStatusActor>>(),
            Substitute.For<IPluginManifestRepository>(),
            new CapturingLogger<DevicesController>(),
            new CommandValidationOptions(CommandValidationMode.Enforce));

        var ok = Assert.IsType<OkObjectResult>(await controller.GetAll(capabilityType, deviceClass, roomId));
        var devices = Assert.IsAssignableFrom<List<DeviceResponse>>(ok.Value);
        Assert.All(devices, d => Assert.False(string.IsNullOrEmpty(d.DeviceClass)));
        return devices.Select(d => d.Name).OrderBy(n => n).ToList();
    }

    private static IDeviceStateRepository StateRepo()
    {
        var repo = Substitute.For<IDeviceStateRepository>();
        repo.GetAllAsync().Returns(new List<DeviceState>());
        repo.GetByDeviceIdsAsync(Arg.Any<IEnumerable<Guid>>()).Returns(new List<DeviceState>());
        return repo;
    }

    private static IRoomRepository RoomRepo()
    {
        var repo = Substitute.For<IRoomRepository>();
        repo.GetAllAsync().Returns(new List<RoomConfiguration>());
        return repo;
    }

    private static IGroupRepository GroupRepo()
    {
        var repo = Substitute.For<IGroupRepository>();
        repo.GetAllAsync().Returns(new List<GroupConfiguration>());
        return repo;
    }

    [Fact]
    public async Task NoFilter_ReturnsEverything() =>
        Assert.Equal(new[] { "hall-fan", "hall-light", "kitchen-light", "kitchen-plug" }, await Names());

    [Fact]
    public async Task CapabilityType_Filter() =>
        Assert.Equal(new[] { "hall-fan", "hall-light", "kitchen-light" }, await Names(capabilityType: "light"));

    [Fact]
    public async Task CapabilityType_Filter_OtherType() =>
        Assert.Equal(new[] { "kitchen-plug" }, await Names(capabilityType: "power"));

    [Fact]
    public async Task DeviceClass_Filter_UsesDeclaredAndInferredClasses()
    {
        Assert.Equal(new[] { "hall-light", "kitchen-light" }, await Names(deviceClass: "light"));
        Assert.Equal(new[] { "hall-fan" }, await Names(deviceClass: "fan"));
        Assert.Equal(new[] { "kitchen-plug" }, await Names(deviceClass: "switch"));
    }

    [Fact]
    public async Task Room_Filter() =>
        Assert.Equal(new[] { "kitchen-light", "kitchen-plug" }, await Names(roomId: Kitchen));

    [Fact]
    public async Task Filters_CombineWithAnd()
    {
        Assert.Equal(new[] { "kitchen-light" }, await Names(capabilityType: "light", roomId: Kitchen));
        Assert.Equal(new[] { "hall-light" }, await Names(capabilityType: "light", deviceClass: "light", roomId: Hall));
        Assert.Empty(await Names(capabilityType: "power", roomId: Hall));
    }

    [Fact]
    public async Task UnknownValues_ReturnNothing()
    {
        Assert.Empty(await Names(capabilityType: "no.such.type"));
        Assert.Empty(await Names(deviceClass: "spaceship"));
        Assert.Empty(await Names(roomId: Guid.NewGuid()));
    }
}

public sealed class GroupsControllerCommandTests
{
    private readonly RegionRecorder _region = new();
    private readonly CapturingLogger<GroupsController> _logger = new();

    private (GroupsController Controller, Guid GroupId) Group(CommandValidationMode mode, params DeviceConfiguration[] members)
    {
        var group = new GroupConfiguration
        {
            Id = Guid.NewGuid(), Name = "Group", RoomId = Guid.Empty, DeviceIds = members.Select(m => m.Id).ToList(),
        };
        var groupRepo = Substitute.For<IGroupRepository>();
        groupRepo.GetByIdAsync(group.Id).Returns(group);

        var controller = new GroupsController(
            groupRepo,
            new InMemoryDeviceRepository(members),
            Substitute.For<IDeviceStateRepository>(),
            Substitute.For<IRoomRepository>(),
            _region.Provider,
            _logger,
            new CommandValidationOptions(mode));
        return (controller, group.Id);
    }

    private static DeviceCommandRequest Request(string key, string json) => new(key, TestDevices.Json(json));

    [Fact]
    public async Task MixedGroup_ForwardsOnlyToTheMemberThatAccepts()
    {
        var dimmable = TestDevices.Device("dimmable", null, null, TestDevices.DimmableLight());
        var onOff = TestDevices.Device("on-off", null, null, TestDevices.OnOffLight());
        var (controller, groupId) = Group(CommandValidationMode.Enforce, dimmable, onOff);

        var result = await controller.SendCommand(groupId, Request("light", """{"brightness":40}"""));

        Assert.IsType<AcceptedResult>(result);
        var command = Assert.Single(_region.Commands);
        Assert.Equal(dimmable.Id, command.DeviceId);
        Assert.Equal(40.0, Assert.IsType<Dictionary<string, object>>(command.Value.ToObject())["brightness"]);
    }

    [Fact]
    public async Task AllMembersAccept_AllReceiveTheCommand()
    {
        var a = TestDevices.Device("a", null, null, TestDevices.DimmableLight());
        var b = TestDevices.Device("b", null, null, TestDevices.OnOffLight());
        var (controller, groupId) = Group(CommandValidationMode.Enforce, a, b);

        var result = await controller.SendCommand(groupId, Request("light", """{"on":true}"""));

        Assert.IsType<AcceptedResult>(result);
        Assert.Equal(new[] { a.Id, b.Id }, _region.Commands.Select(c => c.DeviceId));
    }

    [Fact]
    public async Task NoMemberAccepts_Returns400WithTheFirstMembersReason_AndTellsNothing()
    {
        var onOff = TestDevices.Device("on-off", null, null, TestDevices.OnOffLight());
        var sensor = TestDevices.Device("sensor", null, null, TestDevices.Cap("temperature", UnitType.Celsius));
        var (controller, groupId) = Group(CommandValidationMode.Enforce, onOff, sensor);

        var result = await controller.SendCommand(groupId, Request("light", """{"brightness":40}"""));

        var body = Assert.IsType<CommandRejectedResponse>(Assert.IsType<BadRequestObjectResult>(result).Value);
        // First member's reason (unknown field), not the second's (unknown capability).
        Assert.Equal(CommandValidator.UnknownField, body.Code);
        Assert.Equal("light", body.CapabilityKey);
        Assert.Contains("brightness", body.Message);
        Assert.False(_region.ToldAnything);
    }

    [Fact]
    public async Task WarnMode_ForwardsToEveryMember_AndLogsEachViolation()
    {
        var dimmable = TestDevices.Device("dimmable", null, null, TestDevices.DimmableLight());
        var onOff = TestDevices.Device("on-off", null, null, TestDevices.OnOffLight());
        var (controller, groupId) = Group(CommandValidationMode.Warn, dimmable, onOff);

        var result = await controller.SendCommand(groupId, Request("light", """{"brightness":40}"""));

        Assert.IsType<AcceptedResult>(result);
        Assert.Equal(2, _region.Commands.Count);
        var warning = Assert.Single(_logger.Entries, e => e.Level == LogLevel.Warning).Message;
        Assert.Contains(onOff.Id.ToString(), warning);
        Assert.Contains("unknown_field", warning);
    }

    [Fact]
    public async Task UnknownGroup_Returns404()
    {
        var (controller, _) = Group(CommandValidationMode.Enforce);

        Assert.IsType<NotFoundResult>(await controller.SendCommand(Guid.NewGuid(), Request("light", "{}")));
    }
}
