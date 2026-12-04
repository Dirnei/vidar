using Vidar.Core.Plugins;

namespace Vidar.Communication.Dyson.Tests;

// The manifest is what the applications page renders for this integration. Its settings keys must
// be exactly the keys the bridge (and, for OAuth integrations, the host's OAuth flow) reads from
// the saved settings — a typo here silently produces a field nobody consumes.
public sealed class PluginManifestTests
{
    private static readonly PluginManifest Manifest = DysonBridgeActor.ManifestDefinition;

    [Fact]
    public void Manifest_HasIdentity()
    {
        Assert.Equal("Dyson", Manifest.DisplayName);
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
        Assert.Equal(new[] { "sign-in", "verify" }, Manifest.Actions.Select(a => a.Id));
        Assert.Equal(PluginActionKind.General, Manifest.Actions[0].Kind);
        Assert.Equal(PluginActionKind.Step, Manifest.Actions[1].Kind);

        var signIn = Manifest.Actions[0];
        Assert.Equal(new[] { "region", "email" }, signIn.Inputs.Select(i => i.Key));
        var region = signIn.Inputs[0];
        Assert.Equal(PluginFieldType.Select, region.Type);
        Assert.Equal("DE", region.DefaultValue);
        // ISO country codes, not region groupings: Dyson rejects anything else.
        Assert.Equal(21, region.Options!.Count);
        Assert.Contains(new PluginFieldOption("DE", "Germany"), region.Options);
        Assert.Contains(new PluginFieldOption("US", "United States"), region.Options);
        Assert.All(region.Options, o => Assert.Equal(2, o.Value.Length));
        Assert.Contains(region.DefaultValue, region.Options.Select(o => o.Value));

        // The verify step asks only for password and code; region, email and the challenge id
        // are carried from the first step.
        var verify = Manifest.Actions[1];
        Assert.Equal(new[] { "password", "otp" }, verify.Inputs.Select(i => i.Key));
        Assert.True(verify.Inputs[0].IsSecret);
        Assert.All(verify.Inputs, i => Assert.True(i.Required));
    }
}
