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
            OAuth: new PluginOAuth("https://example.test/authorize", "a b"));

        var json = JsonSerializer.Serialize(
            ManifestResponse.From(manifest), new JsonSerializerOptions(JsonSerializerDefaults.Web));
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
    }
}
