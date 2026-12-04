using Microsoft.AspNetCore.Mvc;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using Vidar.Core.Capabilities;
using Vidar.Core.Model;
using Vidar.Host.Api;
using Vidar.Host.Persistence;
using Vidar.Host.Tests.Api;

namespace Vidar.Host.Tests.Persistence;

// The startup pass that turns the room labels of the first integration that had rooms into the
// generic ones. It also documents the mapping for a rollback:
//   externalRoomId   <- loxoneRoomUuid
//   externalRoomName <- loxoneRoomName
//   externalScope    <- serial (copied; `serial` itself stays)
// No live MongoDB is needed: the pass works on the stored Settings / Metadata document.
public sealed class ExternalRoomLabelMigrationTests
{
    private static BsonDocument LegacyLabels() => new()
    {
        ["serial"] = "AAA",
        ["uuid"] = "u1",
        ["type"] = "Switch",
        ["name"] = "Kitchen Relay",
        ["loxoneRoomUuid"] = "r1",
        ["loxoneRoomName"] = "OG Kitchen",
    };

    [Fact]
    public void Renames_the_legacy_keys_and_adds_the_scope_from_the_serial()
    {
        var labels = LegacyLabels();

        var changed = DataMigration.RenameExternalRoomLabels(labels);

        Assert.True(changed);
        Assert.Equal("r1", labels["externalRoomId"].AsString);
        Assert.Equal("OG Kitchen", labels["externalRoomName"].AsString);
        Assert.Equal("AAA", labels["externalScope"].AsString);
        Assert.False(labels.Contains("loxoneRoomUuid"));
        Assert.False(labels.Contains("loxoneRoomName"));
        // Everything else, the serial included, is untouched.
        Assert.Equal("AAA", labels["serial"].AsString);
        Assert.Equal("u1", labels["uuid"].AsString);
        Assert.Equal("Switch", labels["type"].AsString);
        Assert.Equal("Kitchen Relay", labels["name"].AsString);
        Assert.Equal(7, labels.ElementCount);
    }

    [Fact]
    public void Second_run_changes_nothing()
    {
        var labels = LegacyLabels();
        DataMigration.RenameExternalRoomLabels(labels);
        var afterFirst = labels.DeepClone().AsBsonDocument;

        var changedAgain = DataMigration.RenameExternalRoomLabels(labels);

        Assert.False(changedAgain);
        Assert.Equal(afterFirst, labels);
    }

    [Fact]
    public void Document_without_room_labels_is_left_alone()
    {
        var labels = new BsonDocument { ["serial"] = "S1", ["host"] = "10.0.0.5", ["generation"] = "2" };
        var before = labels.DeepClone().AsBsonDocument;

        Assert.False(DataMigration.RenameExternalRoomLabels(labels));
        Assert.Equal(before, labels);
    }

    [Fact]
    public void Already_generic_labels_win_over_a_leftover_legacy_key()
    {
        var labels = new BsonDocument
        {
            ["serial"] = "AAA",
            ["externalRoomId"] = "new", ["externalRoomName"] = "New", ["externalScope"] = "AAA",
            ["loxoneRoomUuid"] = "old",
        };

        Assert.True(DataMigration.RenameExternalRoomLabels(labels));

        Assert.Equal("new", labels["externalRoomId"].AsString);
        Assert.False(labels.Contains("loxoneRoomUuid"));
        Assert.False(DataMigration.RenameExternalRoomLabels(labels));
    }

    [Fact]
    public void Device_without_serial_gets_no_scope()
    {
        var labels = new BsonDocument { ["loxoneRoomUuid"] = "r1" };

        DataMigration.RenameExternalRoomLabels(labels);

        Assert.Equal("r1", labels["externalRoomId"].AsString);
        Assert.False(labels.Contains("externalScope"));
    }

    // Upgrade with existing mappings: after the pass (run twice), the rooms of devices labelled in
    // the previous form are listed with their stored mapping, accepting a device from such a room
    // lands in the mapped room, and no accepted device changed room.
    [Fact]
    public async Task After_the_pass_existing_mappings_still_resolve()
    {
        BsonClassMapRegistration.Register();
        var vidarRoom = Guid.NewGuid();
        var mappings = new InMemoryRoomMappingRepository();
        await mappings.UpsertAsync(new RoomMapping
        {
            Id = Guid.NewGuid(), PluginId = "loxone", Serial = "AAA",
            ExternalRoomId = "r1", ExternalRoomName = "OG Kitchen", VidarRoomId = vidarRoom,
        });

        // An accepted device as it is stored today, run through the pass twice.
        var stored = new DeviceConfiguration
        {
            Id = Guid.NewGuid(), Name = "Kitchen Relay", RoomId = vidarRoom,
            CommunicationType = "loxone", NativeId = "AAA/u1", Capabilities = new List<CapabilityDescriptor>(),
            Settings = new Dictionary<string, string>
            {
                ["serial"] = "AAA", ["uuid"] = "u1", ["loxoneRoomUuid"] = "r1", ["loxoneRoomName"] = "OG Kitchen",
            },
        }.ToBsonDocument();
        Assert.True(DataMigration.RenameExternalRoomLabels(stored["Settings"].AsBsonDocument));
        Assert.False(DataMigration.RenameExternalRoomLabels(stored["Settings"].AsBsonDocument));
        var device = BsonSerializer.Deserialize<DeviceConfiguration>(stored);

        // And a still-discovered device of the same Miniserver, other room.
        var discoveredDoc = new DiscoveredDevice
        {
            Id = Guid.NewGuid(), CommunicationType = "loxone", NativeId = "AAA/u2",
            Capabilities = new List<CapabilityDescriptor>(),
            Metadata = new Dictionary<string, string>
            {
                ["serial"] = "AAA", ["uuid"] = "u2", ["loxoneRoomUuid"] = "r2", ["loxoneRoomName"] = "Living",
            },
        }.ToBsonDocument();
        Assert.True(DataMigration.RenameExternalRoomLabels(discoveredDoc["Metadata"].AsBsonDocument));
        Assert.False(DataMigration.RenameExternalRoomLabels(discoveredDoc["Metadata"].AsBsonDocument));
        var discovered = BsonSerializer.Deserialize<DiscoveredDevice>(discoveredDoc);

        var deviceRepo = new RoomMappingsControllerTests.FakeDeviceRepo([device]);
        var discoveredRepo = NSubstitute.Substitute.For<IDiscoveredDeviceRepository>();
        NSubstitute.SubstituteExtensions.Returns(discoveredRepo.GetAllAsync(), new List<DiscoveredDevice> { discovered });
        var roomRepo = NSubstitute.Substitute.For<IRoomRepository>();
        NSubstitute.SubstituteExtensions.Returns(roomRepo.GetAllAsync(),
            new List<RoomConfiguration> { new() { Id = vidarRoom, Name = "Kitchen" } });
        var controller = new RoomMappingsController(mappings, discoveredRepo, deviceRepo, roomRepo);

        var ok = Assert.IsType<OkObjectResult>(await controller.GetRooms("loxone"));
        var rooms = Assert.IsType<List<ExternalRoomResponse>>(ok.Value);

        Assert.Equal(2, rooms.Count);
        var kitchen = rooms.Single(r => r.ExternalRoomId == "r1");
        Assert.Equal("AAA", kitchen.Scope);
        Assert.Equal("OG Kitchen", kitchen.ExternalRoomName);
        Assert.Equal(vidarRoom, kitchen.VidarRoomId);
        Assert.Equal("Kitchen", kitchen.VidarRoomName);
        Assert.Null(rooms.Single(r => r.ExternalRoomId == "r2").VidarRoomId);

        Assert.Equal(vidarRoom, device.RoomId);     // no device changed room
        Assert.Empty(deviceRepo.Updated);
    }
}
