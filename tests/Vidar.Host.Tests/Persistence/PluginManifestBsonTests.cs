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
}
