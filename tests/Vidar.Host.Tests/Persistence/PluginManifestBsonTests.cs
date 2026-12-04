using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using Vidar.Core.Plugins;
using Vidar.Host.Persistence;

namespace Vidar.Host.Tests.Persistence;

// The manifest types are immutable records; this guards that the registered class maps can write
// and read them back (no live MongoDB needed).
public sealed class PluginManifestBsonTests
{
    [Fact]
    public void ManifestDocument_RoundTripsThroughBson()
    {
        BsonClassMapRegistration.Register();

        var doc = new PluginManifestDocument
        {
            Id = "bambu",
            Manifest = new PluginManifest(
                "Bambu Lab", "B", "3D printers",
                new List<PluginField> { new("pollInterval", "Poll interval", PluginFieldType.Number, DefaultValue: "10") },
                new List<PluginAction>
                {
                    new("add-device", "Add printer", PluginActionKind.AddDevice,
                        new List<PluginField>
                        {
                            new("host", "IP", Placeholder: "192.168.1.50", Required: true),
                            new("accessCode", "Access code", PluginFieldType.Password, Required: true),
                        }, "Adds a printer"),
                }),
        };

        var bson = doc.ToBsonDocument();
        Assert.Equal("bambu", bson["_id"].AsString);

        var back = BsonSerializer.Deserialize<PluginManifestDocument>(bson);

        Assert.Equal("bambu", back.Id);
        Assert.Equal(doc.Manifest.DisplayName, back.Manifest.DisplayName);
        Assert.Equal(doc.Manifest.Settings, back.Manifest.Settings);
        var action = Assert.Single(back.Manifest.Actions);
        Assert.Equal(PluginActionKind.AddDevice, action.Kind);
        Assert.Equal("Adds a printer", action.Description);
        Assert.Equal(doc.Manifest.Actions[0].Inputs, action.Inputs);
        Assert.True(action.Inputs[1].IsSecret);
    }

    [Fact]
    public void ManifestDocument_WithSelectOptions_DeviceSettings_AndOAuth_RoundTripsThroughBson()
    {
        BsonClassMapRegistration.Register();

        var doc = new PluginManifestDocument
        {
            Id = "rich",
            Manifest = new PluginManifest(
                "Rich", "R", "",
                new List<PluginField>(),
                new List<PluginAction>
                {
                    new("verify", "Verify", PluginActionKind.Step,
                        new List<PluginField>
                        {
                            new("region", "Region", PluginFieldType.Select, Options: new List<PluginFieldOption>
                            {
                                new("EU", "Europe"), new("US", "United States"),
                            }),
                        }),
                },
                DeviceSettings: new List<PluginField> { new("host", "Host / IP") },
                OAuth: new PluginOAuth("https://example.test/authorize", "a b")),
        };

        var back = BsonSerializer.Deserialize<PluginManifestDocument>(doc.ToBsonDocument());

        var action = Assert.Single(back.Manifest.Actions);
        Assert.Equal(PluginActionKind.Step, action.Kind);
        Assert.Equal(PluginFieldType.Select, action.Inputs[0].Type);
        Assert.Equal(new[] { "EU", "US" }, action.Inputs[0].Options!.Select(o => o.Value));
        Assert.Equal("host", Assert.Single(back.Manifest.DeviceSettings!).Key);
        Assert.Equal(new PluginOAuth("https://example.test/authorize", "a b"), back.Manifest.OAuth);
    }

    // A manifest stored before these members existed must still load.
    [Fact]
    public void ManifestDocument_StoredWithoutNewMembers_StillLoads()
    {
        BsonClassMapRegistration.Register();

        var bson = new PluginManifestDocument
        {
            Id = "old",
            Manifest = new PluginManifest("Old", "O", "",
                new List<PluginField> { new("host", "Host") }, new List<PluginAction>()),
        }.ToBsonDocument();
        var manifest = bson["Manifest"].AsBsonDocument;
        manifest.Remove("DeviceSettings");
        manifest.Remove("OAuth");
        manifest["Settings"].AsBsonArray[0].AsBsonDocument.Remove("Options");

        var back = BsonSerializer.Deserialize<PluginManifestDocument>(bson);

        Assert.Equal("Old", back.Manifest.DisplayName);
        Assert.Null(back.Manifest.DeviceSettings);
        Assert.Null(back.Manifest.OAuth);
        Assert.Null(back.Manifest.Settings[0].Options);
    }

    [Fact]
    public void ManifestDocument_WithUiCards_RoundTripsThroughBson_AndLoadsWithoutThem()
    {
        BsonClassMapRegistration.Register();

        var doc = new PluginManifestDocument
        {
            Id = "tv",
            Manifest = new PluginManifest(
                "TV", "T", "", new List<PluginField>(), new List<PluginAction>(),
                Ui: new PluginUi(new List<PluginUiCard>
                {
                    new("card.js", DeviceClass: "tv", Version: "0123456789abcdef"),
                    new("extra.js", CapabilityTypes: new List<string> { "media.volume" },
                        CoversAll: false, Covers: new List<string> { "media.volume" }),
                })),
        };

        var bson = doc.ToBsonDocument();
        var back = BsonSerializer.Deserialize<PluginManifestDocument>(bson);

        Assert.Equal(2, back.Manifest.Ui!.Cards.Count);
        Assert.Equal(new PluginUiCard("card.js", DeviceClass: "tv", Version: "0123456789abcdef"), back.Manifest.Ui.Cards[0]);
        Assert.False(back.Manifest.Ui.Cards[1].CoversAll);
        Assert.Equal(new[] { "media.volume" }, back.Manifest.Ui.Cards[1].CapabilityTypes);
        Assert.Equal(new[] { "media.volume" }, back.Manifest.Ui.Cards[1].Covers);

        // A manifest stored before the UI section existed.
        bson["Manifest"].AsBsonDocument.Remove("Ui");
        Assert.Null(BsonSerializer.Deserialize<PluginManifestDocument>(bson).Manifest.Ui);
    }
}
