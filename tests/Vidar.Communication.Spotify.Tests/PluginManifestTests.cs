using Vidar.Core.Plugins;

namespace Vidar.Communication.Spotify.Tests;

// The manifest is what the applications page renders for this integration. Its settings keys must
// be exactly the keys the bridge (and, for OAuth integrations, the host's OAuth flow) reads from
// the saved settings — a typo here silently produces a field nobody consumes.
public sealed class PluginManifestTests
{
    private static readonly PluginManifest Manifest = SpotifyBridgeActor.ManifestDefinition;

    [Fact]
    public void Manifest_HasIdentity()
    {
        Assert.Equal("Spotify", Manifest.DisplayName);
        Assert.False(string.IsNullOrWhiteSpace(Manifest.Icon));
        Assert.False(string.IsNullOrWhiteSpace(Manifest.Description));
    }

    [Fact]
    public void Manifest_SettingsKeys_MatchTheKeysTheBridgeReads()
    {
        Assert.Equal(new[] { "clientId", "clientSecret", "oauthScopes" }, Manifest.Settings.Select(f => f.Key));
        Assert.Equal(new[] { "clientSecret" }, Manifest.Settings.Where(f => f.IsSecret).Select(f => f.Key));
    }

    [Fact]
    public void Manifest_Actions()
    {
        Assert.Equal(new[] { "rescan" }, Manifest.Actions.Select(a => a.Id));
    }

    // The host's OAuth endpoints serve exactly the plugins that declare the flow. The values are
    // the ones the host had built in before: the fixed Spotify authorize endpoint and the scopes
    // the `oauthScopes` settings field defaults to.
    [Fact]
    public void Manifest_DeclaresOAuth_WithTheDefaultEndpointAndScopes()
    {
        Assert.NotNull(Manifest.OAuth);
        Assert.Equal("https://accounts.spotify.com/authorize", Manifest.OAuth!.AuthorizeEndpoint);
        Assert.Equal("user-read-playback-state user-modify-playback-state user-read-currently-playing", Manifest.OAuth.Scopes);
        Assert.Equal(Manifest.Settings.Single(f => f.Key == "oauthScopes").DefaultValue, Manifest.OAuth.Scopes);
    }
}
