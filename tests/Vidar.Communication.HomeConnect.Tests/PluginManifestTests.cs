using Vidar.Core.Plugins;

namespace Vidar.Communication.HomeConnect.Tests;

// The manifest is what the applications page renders for this integration. Its settings keys must
// be exactly the keys the bridge (and, for OAuth integrations, the host's OAuth flow) reads from
// the saved settings — a typo here silently produces a field nobody consumes.
public sealed class PluginManifestTests
{
    private static readonly PluginManifest Manifest = HomeConnectBridgeActor.ManifestDefinition;

    [Fact]
    public void Manifest_HasIdentity()
    {
        Assert.Equal("Home Connect", Manifest.DisplayName);
        Assert.False(string.IsNullOrWhiteSpace(Manifest.Icon));
        Assert.False(string.IsNullOrWhiteSpace(Manifest.Description));
    }

    [Fact]
    public void Manifest_SettingsKeys_MatchTheKeysTheBridgeReads()
    {
        Assert.Equal(new[] { "clientId", "clientSecret", "oauthAuthorizeEndpoint", "oauthTokenEndpoint", "oauthScopes" }, Manifest.Settings.Select(f => f.Key));
        Assert.Equal(new[] { "clientSecret" }, Manifest.Settings.Where(f => f.IsSecret).Select(f => f.Key));
    }

    [Fact]
    public void Manifest_Actions()
    {
        Assert.Equal(Array.Empty<string>(), Manifest.Actions.Select(a => a.Id));
    }

    // The host's OAuth endpoints serve exactly the plugins that declare the flow. The declared
    // values equal the defaults of the two settings fields that can override them.
    [Fact]
    public void Manifest_DeclaresOAuth_WithTheDefaultEndpointAndScopes()
    {
        Assert.NotNull(Manifest.OAuth);
        Assert.Equal("https://api.home-connect.com/security/oauth/authorize", Manifest.OAuth!.AuthorizeEndpoint);
        Assert.Equal("IdentifyAppliance Monitor Settings Control", Manifest.OAuth.Scopes);
        Assert.Equal(Manifest.Settings.Single(f => f.Key == "oauthAuthorizeEndpoint").DefaultValue, Manifest.OAuth.AuthorizeEndpoint);
        Assert.Equal(Manifest.Settings.Single(f => f.Key == "oauthScopes").DefaultValue, Manifest.OAuth.Scopes);
    }
}
