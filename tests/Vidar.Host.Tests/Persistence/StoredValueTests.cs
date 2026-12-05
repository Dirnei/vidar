using System.Dynamic;
using System.Text.Json;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using Vidar.Core.Model;
using Vidar.Core.Wire;
using Vidar.Host.Persistence;

namespace Vidar.Host.Tests.Persistence;

// The wire contract must not change what is stored or what the REST API and the event stream
// return. These tests pin the conversion from a wire value to a stored / JSON value.
public sealed class StoredValueTests
{
    [Fact]
    public void EveryKind_IsStoredAsThePlainValueItWasBefore()
    {
        Assert.True(Assert.IsType<bool>(StoredValue.For(true)));
        Assert.Equal("auto", Assert.IsType<string>(StoredValue.For("auto")));
        Assert.Equal(21.5, Assert.IsType<double>(StoredValue.For(21.5)));
        Assert.Null(StoredValue.For(CapabilityValue.None));

        var light = Assert.IsType<Dictionary<string, object>>(StoredValue.For(
            CapabilityValue.From(new Dictionary<string, object> { ["on"] = true, ["brightness"] = 50.0 })));
        Assert.Equal(true, light["on"]);
        Assert.Equal(50.0, light["brightness"]);

        var zones = Assert.IsType<List<object>>(StoredValue.For(CapabilityValue.From(
            new List<object> { new Dictionary<string, object> { ["id"] = "kitchen", ["active"] = true } })));
        Assert.Equal("kitchen", Assert.IsType<Dictionary<string, object>>(Assert.Single(zones))["id"]);
    }

    [Fact]
    public void CommandNumber_IsStoredAsADouble_AsBeforeTheWireContract()
    {
        // The command endpoints have always turned every JSON number into a double.
        Assert.Equal(0.0, Assert.IsType<double>(StoredValue.For(CapabilityValue.Number(0))));
        Assert.Equal(40.0, Assert.IsType<double>(StoredValue.For(CapabilityValue.Number(40))));
    }

    [Fact]
    public void WholeNumber_KeepsTheIntegerTypeTheCapabilityIsStoredWithToday()
    {
        Assert.Equal(31L, Assert.IsType<long>(StoredValue.For(31, previous: 30L)));
        Assert.Equal(8, Assert.IsType<int>(StoredValue.For(8, previous: 7)));
        Assert.Equal(0, Assert.IsType<int>(StoredValue.For(0.0, previous: 7)));
        // Stored as a double today: stays a double, whole or not.
        Assert.Equal(22.0, Assert.IsType<double>(StoredValue.For(22, previous: 21.0)));
        // Nothing stored yet, or another kind stored: a double.
        Assert.Equal(5.0, Assert.IsType<double>(StoredValue.For(5)));
        Assert.Equal(5.0, Assert.IsType<double>(StoredValue.For(5, previous: "five")));
    }

    [Fact]
    public void NumberThatDoesNotFitTheStoredIntegerType_IsStoredAsADouble()
    {
        Assert.Equal(30.5, Assert.IsType<double>(StoredValue.For(30.5, previous: 30L)));
        Assert.Equal(30.5, Assert.IsType<double>(StoredValue.For(30.5, previous: 30)));
        Assert.Equal(5_000_000_000d, Assert.IsType<double>(StoredValue.For(5_000_000_000d, previous: 30)));
        Assert.Equal(5_000_000_000L, Assert.IsType<long>(StoredValue.For(5_000_000_000d, previous: 30L)));
    }

    [Fact]
    public void FieldsOfAnObject_KeepTheirStoredIntegerTypes_FromMemoryAndFromADocument()
    {
        var incoming = CapabilityValue.From(new Dictionary<string, object>
        {
            ["on"] = true, ["brightness"] = 50, ["installed_version"] = 16777241L, ["added"] = 3,
        });

        // In memory the previous value is a Dictionary ...
        var inMemory = new Dictionary<string, object> { ["on"] = false, ["brightness"] = 40, ["installed_version"] = 16777240L };
        var kept = Assert.IsType<Dictionary<string, object>>(StoredValue.For(incoming, inMemory));
        Assert.Equal(50, Assert.IsType<int>(kept["brightness"]));
        Assert.Equal(16777241L, Assert.IsType<long>(kept["installed_version"]));
        Assert.True(Assert.IsType<bool>(kept["on"]));
        Assert.Equal(3.0, Assert.IsType<double>(kept["added"]));

        // ... and a document stored without a type discriminator comes back as an ExpandoObject.
        dynamic loaded = new ExpandoObject();
        loaded.on = false;
        loaded.brightness = 40;
        loaded.installed_version = 16777240L;
        var keptAfterRestart = Assert.IsType<Dictionary<string, object>>(StoredValue.For(incoming, (object)loaded));
        Assert.Equal(50, Assert.IsType<int>(keptAfterRestart["brightness"]));
        Assert.Equal(16777241L, Assert.IsType<long>(keptAfterRestart["installed_version"]));
    }

    [Theory]
    [InlineData(30)]
    [InlineData(0)]
    [InlineData(-7)]
    [InlineData(1_700_000_000_000)]
    public void WholeNumber_ReadsTheSameInJson_WhetherStoredAsIntegerOrDouble(long whole)
    {
        // What a REST client and the event stream see does not depend on the stored numeric type.
        var asDouble = JsonSerializer.Serialize(new { value = StoredValue.For(CapabilityValue.Number(whole)) });
        var asLong = JsonSerializer.Serialize(new { value = (object)whole });

        Assert.Equal(asLong, asDouble);
    }

    [Fact]
    public void EventStreamPayload_KeepsItsShape()
    {
        static string Push(CapabilityValue value) => JsonSerializer.Serialize(new { capability = "k", value = value.ToObject() });

        Assert.Equal("{\"capability\":\"k\",\"value\":21.5}", Push(21.5));
        Assert.Equal("{\"capability\":\"k\",\"value\":30}", Push(30));
        Assert.Equal("{\"capability\":\"k\",\"value\":true}", Push(true));
        Assert.Equal("{\"capability\":\"k\",\"value\":\"auto\"}", Push("auto"));
        Assert.Equal("{\"capability\":\"k\",\"value\":null}", Push(CapabilityValue.None));
        Assert.Equal("{\"capability\":\"k\",\"value\":{\"on\":true,\"brightness\":50}}",
            Push(CapabilityValue.From(new Dictionary<string, object> { ["on"] = true, ["brightness"] = 50 })));
        Assert.Equal("{\"capability\":\"k\",\"value\":[{\"id\":\"kitchen\",\"active\":true}]}",
            Push(CapabilityValue.From(new List<object> { new Dictionary<string, object> { ["id"] = "kitchen", ["active"] = true } })));
    }

    [Fact]
    public void StoredValues_KeepTheirBsonTypes_AndReadBackUnchanged()
    {
        BsonClassMapRegistration.Register();
        var state = new DeviceState
        {
            DeviceId = Guid.NewGuid(),
            LastUpdated = DateTime.UtcNow,
            States = new Dictionary<string, object>
            {
                ["switch"] = StoredValue.For(true)!,
                ["temperature"] = StoredValue.For(21.5)!,
                ["command_zero"] = StoredValue.For(CapabilityValue.Number(0))!,
                ["volume"] = StoredValue.For(31, previous: 30L)!,
                ["level"] = StoredValue.For(8, previous: 7)!,
                ["mode"] = StoredValue.For("auto")!,
                ["light"] = StoredValue.For(CapabilityValue.From(new Dictionary<string, object> { ["on"] = true, ["brightness"] = 50.0 }))!,
                ["zones"] = StoredValue.For(CapabilityValue.From(new List<object> { new Dictionary<string, object> { ["id"] = "kitchen" } }))!,
                ["now_playing"] = StoredValue.For(CapabilityValue.None)!,
            },
        };

        var states = state.ToBsonDocument()["States"].AsBsonDocument;

        Assert.Equal(BsonType.Boolean, states["switch"].BsonType);
        Assert.Equal(BsonType.Double, states["temperature"].BsonType);
        Assert.Equal(BsonType.Double, states["command_zero"].BsonType);
        Assert.Equal(BsonType.Int64, states["volume"].BsonType);
        Assert.Equal(BsonType.Int32, states["level"].BsonType);
        Assert.Equal(BsonType.String, states["mode"].BsonType);
        // An object of fields is a Dictionary<string, object>, exactly what plugins reported
        // before: the object serializer writes it as { _t: <dictionary type>, _v: { fields } }.
        Assert.Equal(BsonType.Document, states["light"].BsonType);
        Assert.Contains("Dictionary", states["light"]["_t"].AsString);
        Assert.Equal(BsonType.Boolean, states["light"]["_v"]["on"].BsonType);
        Assert.Equal(BsonType.Double, states["light"]["_v"]["brightness"].BsonType);
        // A list is a List<object>, written as a plain array.
        Assert.Equal(BsonType.Array, states["zones"].BsonType);
        Assert.Equal(BsonType.Null, states["now_playing"].BsonType);

        var back = BsonSerializer.Deserialize<DeviceState>(state.ToBsonDocument());
        Assert.Equal(true, back.States["switch"]);
        Assert.Equal(21.5, back.States["temperature"]);
        Assert.Equal(31L, back.States["volume"]);
        Assert.Equal(8, back.States["level"]);
        Assert.Equal("auto", back.States["mode"]);
        Assert.Null(back.States["now_playing"]);
        Assert.IsType<Dictionary<string, object>>(back.States["light"]);
        Assert.IsType<List<object>>(back.States["zones"]);
        // A stored value of any kind converts back into a wire value.
        Assert.Equal(CapabilityValue.From(state.States["light"]), CapabilityValue.From(back.States["light"]));
        Assert.Equal(CapabilityValue.From(state.States["zones"]), CapabilityValue.From(back.States["zones"]));
    }

    [Fact]
    public void HistoryEntries_KeepTheirBsonTypes()
    {
        BsonClassMapRegistration.Register();

        var command = new CommandHistoryEntry
        {
            DeviceId = Guid.NewGuid(), Capability = "fan_speed", Source = "api", Timestamp = DateTime.UtcNow,
            Value = StoredValue.For(CapabilityValue.Number(0))!,
        };
        var trigger = new CommandHistoryEntry
        {
            DeviceId = Guid.NewGuid(), Capability = "dock", Source = "api", Timestamp = DateTime.UtcNow,
            Value = StoredValue.For(true)!,
        };
        var state = new StateHistoryEntry
        {
            DeviceId = Guid.NewGuid(), Capability = "volume", Timestamp = DateTime.UtcNow,
            Value = StoredValue.For(31, previous: 30L)!,
        };

        Assert.Equal(BsonType.Double, command.ToBsonDocument()["Value"].BsonType);
        Assert.Equal(BsonType.Boolean, trigger.ToBsonDocument()["Value"].BsonType);
        Assert.Equal(BsonType.Int64, state.ToBsonDocument()["Value"].BsonType);
        Assert.Equal(0.0, BsonSerializer.Deserialize<CommandHistoryEntry>(command.ToBsonDocument()).Value);
    }
}
