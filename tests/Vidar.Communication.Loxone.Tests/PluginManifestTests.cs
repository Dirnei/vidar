using Vidar.Core.Plugins;

namespace Vidar.Communication.Loxone.Tests;

// The manifest is what the applications page renders for this integration. Its settings keys must
// be exactly the keys the bridge (and, for OAuth integrations, the host's OAuth flow) reads from
// the saved settings — a typo here silently produces a field nobody consumes.
public sealed class PluginManifestTests
{
    private static readonly PluginManifest Manifest = LoxoneBridgeActor.ManifestDefinition;

    [Fact]
    public void Manifest_HasIdentity()
    {
        Assert.Equal("Loxone", Manifest.DisplayName);
        Assert.False(string.IsNullOrWhiteSpace(Manifest.Icon));
        Assert.False(string.IsNullOrWhiteSpace(Manifest.Description));
    }

    [Fact]
    public void Manifest_SettingsKeys_MatchTheKeysTheBridgeReads()
    {
        Assert.Equal(Array.Empty<string>(), Manifest.Settings.Select(f => f.Key));
        Assert.Equal(Array.Empty<string>(), Manifest.Settings.Where(f => f.IsSecret).Select(f => f.Key));
    }

    // Without a Miniserver there is nothing to remove: only "add" is offered.
    [Fact]
    public void Manifest_Actions()
    {
        var add = Assert.Single(Manifest.Actions);
        Assert.Equal("add-miniserver", add.Id);
        Assert.Equal(PluginActionKind.General, add.Kind);
        Assert.Equal(new[] { "host", "user", "password" }, add.Inputs.Select(i => i.Key));
        Assert.All(add.Inputs, i => Assert.True(i.Required));
        Assert.True(add.Inputs[2].IsSecret);
    }

    [Fact]
    public void Manifest_WithMiniservers_OffersRemoveWithOneChoicePerMiniserver()
    {
        var manifest = LoxoneBridgeActor.BuildManifest(new List<LoxoneMiniserver>
        {
            new("AAA", "10.0.0.5", "admin", "secret"),
            new("BBB", "10.0.0.6", "admin", "secret"),
        });

        Assert.Equal(new[] { "add-miniserver", "remove-miniserver" }, manifest.Actions.Select(a => a.Id));
        var serial = Assert.Single(manifest.Actions[1].Inputs);
        Assert.Equal("serial", serial.Key);
        Assert.Equal(PluginFieldType.Select, serial.Type);
        Assert.True(serial.Required);
        Assert.Equal(new[] { "AAA", "BBB" }, serial.Options!.Select(o => o.Value));
        Assert.Equal("AAA", serial.DefaultValue);
        // A choice names the Miniserver; it never carries its credentials.
        Assert.All(serial.Options!, o => Assert.DoesNotContain("secret", o.Label));
        Assert.Contains("10.0.0.5", serial.Options![0].Label);
    }
}
