using System.Reflection;
using Vidar.Host.Api;
using Xunit;

namespace Vidar.Host.Tests.OAuth;

// The host used to carry a built-in list of OAuth integrations (with Spotify in it) and a map of
// default endpoints. Both are gone: an integration declares the flow in its manifest
// (PluginManifest.OAuth). The behaviour is covered in Api/OAuthControllerTests; this guards that
// no such list creeps back in.
public class OAuthControllerSpotifyTests
{
    [Fact]
    public void Controller_HasNoBuiltInListOfIntegrations()
    {
        var statics = typeof(OAuthController)
            .GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)
            .Select(f => f.Name)
            .ToList();

        Assert.DoesNotContain("KnownIntegrations", statics);
        Assert.DoesNotContain("DefaultAuthorizeEndpoints", statics);
        Assert.Equal(new[] { "PendingStates" }, statics);
    }
}
