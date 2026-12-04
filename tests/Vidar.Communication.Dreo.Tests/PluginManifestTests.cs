using Vidar.Core.Plugins;

namespace Vidar.Communication.Dreo.Tests;

// The manifest is what the applications page renders for this integration. Its settings keys must
// be exactly the keys the bridge (and, for OAuth integrations, the host's OAuth flow) reads from
// the saved settings — a typo here silently produces a field nobody consumes.
public sealed class PluginManifestTests
{
    private static readonly PluginManifest Manifest = DreoBridgeActor.ManifestDefinition;

    [Fact]
    public void Manifest_HasIdentity()
    {
        Assert.Equal("Dreo", Manifest.DisplayName);
        Assert.False(string.IsNullOrWhiteSpace(Manifest.Icon));
        Assert.False(string.IsNullOrWhiteSpace(Manifest.Description));
    }

    [Fact]
    public void Manifest_SettingsKeys_MatchTheKeysTheBridgeReads()
    {
        Assert.Equal(Array.Empty<string>(), Manifest.Settings.Select(f => f.Key));
        Assert.Equal(Array.Empty<string>(), Manifest.Settings.Where(f => f.IsSecret).Select(f => f.Key));
    }

    [Fact]
    public void Manifest_Actions()
    {
        var signIn = Assert.Single(Manifest.Actions);
        Assert.Equal("sign-in", signIn.Id);
        Assert.Equal(PluginActionKind.General, signIn.Kind);
        Assert.Equal(new[] { "email", "password" }, signIn.Inputs.Select(i => i.Key));
        Assert.All(signIn.Inputs, i => Assert.True(i.Required));
        Assert.False(signIn.Inputs[0].IsSecret);
        Assert.True(signIn.Inputs[1].IsSecret);
    }
}
