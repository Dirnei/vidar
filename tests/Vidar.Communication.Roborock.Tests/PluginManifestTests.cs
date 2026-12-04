using Vidar.Core.Plugins;

namespace Vidar.Communication.Roborock.Tests;

// The manifest is what the applications page renders for this integration. Its settings keys must
// be exactly the keys the bridge (and, for OAuth integrations, the host's OAuth flow) reads from
// the saved settings — a typo here silently produces a field nobody consumes.
public sealed class PluginManifestTests
{
    private static readonly PluginManifest Manifest = RoborockBridgeActor.ManifestDefinition;

    [Fact]
    public void Manifest_HasIdentity()
    {
        Assert.Equal("Roborock", Manifest.DisplayName);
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
        Assert.Equal(new[] { "sign-in", "sign-in-code", "enter-code" }, Manifest.Actions.Select(a => a.Id));
        Assert.Equal(
            new[] { PluginActionKind.General, PluginActionKind.General, PluginActionKind.Step },
            Manifest.Actions.Select(a => a.Kind));

        Assert.Equal(new[] { "email", "password" }, Manifest.Actions[0].Inputs.Select(i => i.Key));
        Assert.True(Manifest.Actions[0].Inputs[1].IsSecret);
        Assert.Equal(new[] { "email" }, Manifest.Actions[1].Inputs.Select(i => i.Key));
        // The code step asks only for the code; the email is carried from the previous step.
        Assert.Equal(new[] { "code" }, Manifest.Actions[2].Inputs.Select(i => i.Key));
        Assert.All(Manifest.Actions.SelectMany(a => a.Inputs), i => Assert.True(i.Required));
    }
}
