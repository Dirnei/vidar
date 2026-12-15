using Vidar.Core.Plugins;

namespace Vidar.Communication.E3dc.Tests;

// The manifest is what the applications page renders for this integration. Its settings keys must
// be exactly the keys the bridge (and, for OAuth integrations, the host's OAuth flow) reads from
// the saved settings — a typo here silently produces a field nobody consumes.
public sealed class PluginManifestTests
{
    private static readonly PluginManifest Manifest = E3dcBridgeActor.ManifestDefinition;

    [Fact]
    public void Manifest_HasIdentity()
    {
        Assert.Equal("E3/DC S10", Manifest.DisplayName);
        Assert.False(string.IsNullOrWhiteSpace(Manifest.Icon));
        Assert.False(string.IsNullOrWhiteSpace(Manifest.Description));
    }

    [Fact]
    public void Manifest_SettingsKeys_MatchTheKeysTheBridgeReads()
    {
        Assert.Equal(new[] { "host", "port", "user", "password", "rscpKey", "pollingInterval" }, Manifest.Settings.Select(f => f.Key));
        Assert.Equal(new[] { "password", "rscpKey" }, Manifest.Settings.Where(f => f.IsSecret).Select(f => f.Key));
    }

    [Fact]
    public void Manifest_DeviceSettings_OfferTheInverterLimit()
    {
        var limit = Assert.Single(Manifest.DeviceSettings!);

        Assert.Equal(Vidar.Core.Model.EnergySystemSettings.InverterLimitKw, limit.Key);
        Assert.Equal("inverterLimitKw", limit.Key);
        Assert.Equal(PluginFieldType.Number, limit.Type);
        Assert.Equal("12", limit.DefaultValue);
        Assert.False(limit.IsSecret);
    }

    [Fact]
    public void Manifest_Actions()
    {
        Assert.Equal(Array.Empty<string>(), Manifest.Actions.Select(a => a.Id));
    }
}
