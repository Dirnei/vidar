using System.Text.Json;
using Vidar.Core.Plugins;
using Vidar.Host.Api.Dto;

namespace Vidar.Host.Tests.Api;

// The frontend reads the manifest by these exact JSON names. Default camel-casing turns the C#
// name "OAuth" into "oAuth", which silently hid the Authorize button, so the names are pinned.
public sealed class ManifestResponseJsonTests
{
    [Fact]
    public void Manifest_SerializesWithTheNamesTheFrontendReads()
    {
        var manifest = new PluginManifest(
            "Some Plugin", "x", "desc",
            new List<PluginField>(), new List<PluginAction>(),
            DeviceSettings: new List<PluginField> { new("host", "Host") },
            OAuth: new PluginOAuth("https://example.test/authorize", "a b"),
            Ui: new PluginUi(new List<PluginUiCard>
            {
                new("card.js", DeviceClass: "tv", CoversAll: false,
                    Covers: new List<string> { "media.volume" },
                    CapabilityTypes: new List<string> { "media.playback" },
                    Version: "0123456789abcdef"),
            }));

        var json = JsonSerializer.Serialize(
            ManifestResponse.From(manifest, "some-plugin"), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using var doc = JsonDocument.Parse(json);
        var names = doc.RootElement.EnumerateObject().Select(p => p.Name).ToList();

        Assert.Contains("oauth", names);
        Assert.DoesNotContain("oAuth", names);
        Assert.Contains("displayName", names);
        Assert.Contains("deviceSettings", names);
        Assert.Contains("settings", names);
        Assert.Contains("actions", names);
        Assert.Equal("https://example.test/authorize",
            doc.RootElement.GetProperty("oauth").GetProperty("authorizeEndpoint").GetString());

        // The UI section, by the names the frontend's card registry reads.
        Assert.Contains("ui", names);
        var card = Assert.Single(doc.RootElement.GetProperty("ui").GetProperty("cards").EnumerateArray());
        Assert.Equal(
            new[] { "asset", "url", "deviceClass", "capabilityTypes", "coversAll", "covers" },
            card.EnumerateObject().Select(p => p.Name));
        Assert.Equal("card.js", card.GetProperty("asset").GetString());
        Assert.Equal("/api/applications/some-plugin/ui/0123456789abcdef/card.js", card.GetProperty("url").GetString());
        Assert.Equal("tv", card.GetProperty("deviceClass").GetString());
        Assert.False(card.GetProperty("coversAll").GetBoolean());
        Assert.Equal("media.volume", card.GetProperty("covers")[0].GetString());
        Assert.Equal("media.playback", card.GetProperty("capabilityTypes")[0].GetString());
    }

    [Fact]
    public void ManifestWithoutUi_SerializesAnEmptyCardList()
    {
        var json = JsonSerializer.Serialize(
            ManifestResponse.From(PluginManifest.Default("plain"), "plain"),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using var doc = JsonDocument.Parse(json);

        Assert.Empty(doc.RootElement.GetProperty("ui").GetProperty("cards").EnumerateArray());
    }
}
