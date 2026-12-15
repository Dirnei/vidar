using System.Runtime.Serialization;
using System.Text;
using Akka.Actor;
using Akka.Configuration;
using Akka.Serialization;
using Akka.TestKit.Xunit2;
using Vidar.Core.Capabilities;
using Vidar.Core.Messages;
using Vidar.Core.Model;
using Vidar.Core.Plugins;
using Vidar.Core.Wire;

namespace Vidar.Core.Tests.Wire;

public sealed class VidarWireSerializerTests : TestKit
{
    public VidarWireSerializerTests()
        : base(ConfigurationFactory.ParseString(VidarWireSerializer.Hocon), "VidarWireSerializerTests") { }

    private (byte[] Bytes, string Manifest, Serializer Serializer) Serialize(object message)
    {
        var serializer = Sys.Serialization.FindSerializerFor(message);
        var manifest = Assert.IsAssignableFrom<SerializerWithStringManifest>(serializer).Manifest(message);
        return (serializer.ToBinary(message), manifest, serializer);
    }

    private T RoundTrip<T>(T message) where T : notnull
    {
        var (bytes, manifest, serializer) = Serialize(message);
        return Assert.IsType<T>(Sys.Serialization.Deserialize(bytes, serializer.Identifier, manifest));
    }

    private T Read<T>(string manifest, string json) =>
        Assert.IsType<T>(Sys.Serialization.Deserialize(Encoding.UTF8.GetBytes(json), VidarWireSerializer.SerializerId, manifest));

    private static CapabilityDescriptor Switch() =>
        new() { Key = "switch", Label = "Switch", Unit = UnitType.OnOff, Commandable = true };

    [Fact]
    public void EveryWireMessage_IsBoundToTheWireSerializer()
    {
        foreach (var (_, type) in WireManifests.All)
        {
            var serializer = Sys.Serialization.FindSerializerForType(type);
            Assert.IsType<VidarWireSerializer>(serializer);
            Assert.Equal(4201, serializer.Identifier);
        }
    }

    [Fact]
    public void RegisterPlugin_WithALiveActorRef_RoundTrips()
    {
        var manifest = new PluginManifest("Test", "T", "A plugin",
            [new PluginField("host", "Host", PluginFieldType.Password, Required: true,
                Options: [new PluginFieldOption("a", "A")])],
            [new PluginAction("add", "Add", PluginActionKind.AddDevice, [new PluginField("ip", "IP")])],
            Ui: new PluginUi([new PluginUiCard("card.js", "light", ["light"], false, ["light"], "abc")]));
        var message = new RegisterPlugin("test", TestActor, manifest, ManifestOnly: true, ProtocolVersion: 7);

        var (bytes, wireName, _) = Serialize(message);
        var back = RoundTrip(message);

        Assert.Equal("RegisterPlugin.v1", wireName);
        Assert.Equal(TestActor, back.PluginActor);
        Assert.Equal("test", back.PluginId);
        Assert.True(back.ManifestOnly);
        Assert.Equal(7, back.ProtocolVersion);
        Assert.Equal(PluginFieldType.Password, back.Manifest!.Settings[0].Type);
        Assert.Equal("A", back.Manifest.Settings[0].Options![0].Label);
        Assert.Equal(PluginActionKind.AddDevice, back.Manifest.Actions[0].Kind);
        Assert.Equal("abc", back.Manifest.Ui!.Cards[0].Version);

        var json = Encoding.UTF8.GetString(bytes);
        Assert.DoesNotContain("$type", json);
        Assert.DoesNotContain("Vidar.Core", json);
        // Enums travel by name; computed members are not data.
        Assert.Contains("\"type\":\"Password\"", json);
        Assert.Contains("\"kind\":\"AddDevice\"", json);
        Assert.DoesNotContain("isSecret", json);

        // The reference still reaches the actor.
        back.PluginActor.Tell("ping");
        ExpectMsg("ping");
    }

    [Fact]
    public void RouteToPlugin_WrapsTheNestedMessageWithItsManifest()
    {
        var deviceId = Guid.NewGuid();
        var registration = new RegisterDeviceForPolling(deviceId, "shelly", "shelly-1", [Switch()],
            new Dictionary<string, string> { ["host"] = "10.0.0.5" });
        var message = new RouteToPlugin("shelly", registration);

        var (bytes, wireName, _) = Serialize(message);
        var back = RoundTrip(message);

        Assert.Equal("RouteToPlugin.v1", wireName);
        var json = Encoding.UTF8.GetString(bytes);
        Assert.Contains("\"manifest\":\"RegisterDeviceForPolling.v1\"", json);
        Assert.Contains("\"payload\":{", json);

        var inner = Assert.IsType<RegisterDeviceForPolling>(back.Message);
        Assert.Equal(deviceId, inner.DeviceId);
        Assert.Equal("shelly-1", inner.NativeId);
        Assert.Equal("10.0.0.5", inner.Settings["host"]);
        Assert.Equal(UnitType.OnOff, inner.Capabilities[0].Unit);
        Assert.True(inner.Capabilities[0].Commandable);
    }

    [Fact]
    public void RouteToPlugin_CarriesACommandWithItsTypedValue()
    {
        var command = new DeviceCommand(Guid.NewGuid(), "dreo", "fan-1", "light",
            CapabilityValue.From(new Dictionary<string, object> { ["on"] = true, ["brightness"] = 50.0 }));

        var back = RoundTrip(new RouteToPlugin("dreo", command));

        var inner = Assert.IsType<DeviceCommand>(back.Message);
        Assert.Equal(command.Value, inner.Value);
        Assert.True(inner.Value.TryGetField("brightness", out var brightness));
        Assert.Equal(50, brightness.AsInt32());
    }

    [Fact]
    public void PluginRegistered_WritesItsRegistrationsInline()
    {
        var message = new PluginRegistered("shelly", true, new Dictionary<string, string> { ["k"] = "v" },
            [new RegisterDeviceForPolling(Guid.NewGuid(), "shelly", "n1", [Switch()], new Dictionary<string, string>())]);

        var (bytes, _, _) = Serialize(message);
        var back = RoundTrip(message);

        Assert.DoesNotContain("\"manifest\"", Encoding.UTF8.GetString(bytes));
        Assert.Equal("n1", Assert.Single(back.Registrations).NativeId);
        Assert.Equal("v", back.Settings["k"]);
    }

    [Fact]
    public void UnknownManifest_ThrowsNamingTheManifestAndTheProtocolVersion()
    {
        var ex = Assert.Throws<SerializationException>(() =>
            Sys.Serialization.Deserialize("{}"u8.ToArray(), VidarWireSerializer.SerializerId, "DeviceCommand.v9"));

        Assert.Contains("DeviceCommand.v9", ex.Message);
        Assert.Contains($"protocol {WireProtocol.Version}", ex.Message);
    }

    [Fact]
    public void UnknownNestedManifest_Throws()
    {
        var ex = Assert.ThrowsAny<Exception>(() => Read<RouteToPlugin>("RouteToPlugin.v1",
            "{\"pluginId\":\"x\",\"message\":{\"manifest\":\"Nope.v1\",\"payload\":{}}}"));
        Assert.Contains("Nope.v1", ex.ToString());
    }

    [Fact]
    public void CommandValueZero_ArrivesAsTheNumberZero()
    {
        var back = Read<DeviceCommand>("DeviceCommand.v1",
            "{\"deviceId\":\"7f1c0f6e-4b54-4c62-9a3b-0c5d7f1e2a01\",\"communicationType\":\"dreo\",\"nativeId\":\"fan\",\"capabilityKey\":\"fan_speed\",\"value\":0}");

        Assert.Equal(CapabilityValueKind.Number, back.Value.Kind);
        Assert.True(back.Value.TryGetNumber(out var number));
        Assert.Equal(0d, number);
        Assert.Equal(0, back.Value.AsInt32());
    }

    [Fact]
    public void TriggerValue_ArrivesAsNone_NeverAsANullReference()
    {
        var back = Read<DeviceCommand>("DeviceCommand.v1",
            "{\"deviceId\":\"7f1c0f6e-4b54-4c62-9a3b-0c5d7f1e2a01\",\"communicationType\":\"x\",\"nativeId\":\"n\",\"capabilityKey\":\"start\",\"value\":null}");
        Assert.True(back.Value.IsNone);

        var omitted = Read<DeviceStateUpdate>("DeviceStateUpdate.v1",
            "{\"deviceId\":\"7f1c0f6e-4b54-4c62-9a3b-0c5d7f1e2a01\",\"capabilityKey\":\"k\",\"value\":null}");
        Assert.True(omitted.Value.IsNone);
    }

    [Fact]
    public void NewerSender_UnknownMemberIsIgnored()
    {
        var back = Read<DeviceHealthChanged>("DeviceHealthChanged.v1",
            "{\"deviceId\":\"7f1c0f6e-4b54-4c62-9a3b-0c5d7f1e2a01\",\"online\":false,\"reason\":\"gone\",\"addedLater\":{\"x\":[1,2]}}");

        Assert.False(back.Online);
        Assert.Equal("gone", back.Reason);
    }

    [Fact]
    public void OlderSender_MissingOptionalMemberTakesItsDefault()
    {
        var status = Read<ApplicationStatusUpdate>("ApplicationStatusUpdate.v1",
            "{\"applicationId\":\"shelly\",\"status\":\"running\",\"deviceCount\":3}");
        Assert.Equal(ApplicationType.Provider, status.Type);
        Assert.Null(status.ErrorMessage);
        Assert.Null(status.Detail);

        var register = Read<RegisterPlugin>("RegisterPlugin.v1", "{\"pluginId\":\"shelly\",\"pluginActor\":\"\"}");
        Assert.False(register.ManifestOnly);
        Assert.Null(register.Manifest);
    }

    [Fact]
    public void OlderSender_DescriptorWithoutHistory_ReadsAsNoDeclaration()
    {
        // A worker built before the history declaration sends descriptors without the member.
        var discovered = Read<DeviceDiscovered>("DeviceDiscovered.v1",
            "{\"deviceId\":\"7f1c0f6e-4b54-4c62-9a3b-0c5d7f1e2a01\",\"communicationType\":\"shelly\"," +
            "\"nativeId\":\"n\",\"capabilities\":[{\"key\":\"power\",\"label\":\"Power\",\"unit\":\"Watts\"," +
            "\"commandable\":false}],\"metadata\":{}}");

        Assert.Null(Assert.Single(discovered.Capabilities).History);
    }

    [Fact]
    public void DescriptorHistory_PartlyDeclared_KeepsTheDefaultsOfTheRest()
    {
        var discovered = Read<DeviceDiscovered>("DeviceDiscovered.v1",
            "{\"deviceId\":\"7f1c0f6e-4b54-4c62-9a3b-0c5d7f1e2a01\",\"communicationType\":\"shelly\"," +
            "\"nativeId\":\"n\",\"capabilities\":[{\"key\":\"power\",\"label\":\"Power\",\"unit\":\"Watts\"," +
            "\"commandable\":false,\"history\":{\"tolerance\":5}}],\"metadata\":{}}");

        var history = Assert.Single(discovered.Capabilities).History;
        Assert.NotNull(history);
        Assert.True(history.Record);
        Assert.Equal(5, history.Tolerance);
        Assert.Null(history.MinIntervalSeconds);
        Assert.False(history.KeepForever);
    }

    [Fact]
    public void Enums_AreExchangedByName()
    {
        var consumer = Read<ApplicationStatusUpdate>("ApplicationStatusUpdate.v1",
            "{\"applicationId\":\"teams\",\"status\":\"running\",\"deviceCount\":0,\"type\":\"Consumer\"}");
        Assert.Equal(ApplicationType.Consumer, consumer.Type);

        var (bytes, _, _) = Serialize(new WebhookHandled(Guid.NewGuid(), WebhookHandleStatus.Failed, "boom", DateTimeOffset.UtcNow));
        Assert.Contains("\"status\":\"Failed\"", Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public void Collections_AreExchangedByContent_WhateverTypeBuiltThem()
    {
        // A collection expression may compile to a type that only exists in the sending assembly;
        // on the wire it is just its content.
        IReadOnlyList<string> nativeIds = ["a", "b"];
        var snapshot = RoundTrip(new DeviceManifestSnapshot("loxone", "serial", nativeIds));
        Assert.Equal(new[] { "a", "b" }, snapshot.NativeIds);

        var discovered = RoundTrip(new DeviceDiscovered(Guid.NewGuid(), "zigbee2mqtt", "0x1",
            [new CapabilityDescriptor
            {
                Key = "light", Label = "Light", Kind = ValueKind.Composite, Type = "light", Commandable = true,
                Fields = [new CapabilityField { Key = "brightness", Label = "Brightness", Kind = ValueKind.Numeric, Min = 0, Max = 100 }],
                Values = ["a"],
                Options = [new CapabilityOption(1, "One")],
            }],
            new Dictionary<string, string> { ["model"] = "bulb" }, "light"));

        var capability = Assert.Single(discovered.Capabilities);
        Assert.Equal(ValueKind.Composite, capability.Kind);
        Assert.Equal(ValueKind.Composite, capability.ValueKind);
        Assert.Equal(100, Assert.Single(capability.Fields!).Max);
        Assert.Equal("One", Assert.Single(capability.Options!).Label);
        Assert.Equal("bulb", discovered.Metadata["model"]);
        Assert.Equal("light", discovered.DeviceClass);
    }

    [Fact]
    public void BinaryPayloads_RoundTrip()
    {
        var data = Enumerable.Range(0, 5000).Select(i => (byte)i).ToArray();

        var chunk = RoundTrip(new UiAssetChunk("card.js", data, 120_000, "abcdef", true));
        Assert.Equal(data, chunk.Data);
        Assert.Equal(120_000, chunk.TotalLength);

        Assert.Equal(data, RoundTrip(new SnapshotResult(data)).Jpeg);
        var none = RoundTrip(new SnapshotResult(null, "camera offline"));
        Assert.Null(none.Jpeg);
        Assert.Equal("camera offline", none.Reason);
    }

    [Fact]
    public void StateValuesOfEveryKind_RoundTrip()
    {
        var deviceId = Guid.NewGuid();
        var now = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        CapabilityValue[] values =
        [
            21.5, true, "auto", CapabilityValue.None,
            CapabilityValue.From(new Dictionary<string, object> { ["on"] = true, ["brightness"] = 50 }),
            CapabilityValue.From(new List<object> { new Dictionary<string, object> { ["id"] = "k", ["active"] = true } }),
        ];

        foreach (var value in values)
        {
            Assert.Equal(value, RoundTrip(new DeviceStateUpdate(deviceId, "k", value)).Value);
            var changed = RoundTrip(new DeviceStateChanged(deviceId, "k", value, now));
            Assert.Equal(value, changed.Value);
            Assert.Equal(now, changed.Timestamp);
            Assert.Equal(DateTimeKind.Utc, changed.Timestamp.Kind);
        }
    }

    [Fact]
    public void WebhookRegistryStarted_RoundTrips()
    {
        Assert.NotNull(RoundTrip(WebhookRegistryStarted.Instance));
    }
}
