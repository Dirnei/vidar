using System.Text.RegularExpressions;
using Vidar.Core.Messages;
using Vidar.Core.Wire;

namespace Vidar.Core.Tests.Wire;

public sealed class WireManifestsTests
{
    private static readonly Type[] WireTypes = typeof(IVidarWire).Assembly.GetTypes()
        .Where(t => typeof(IVidarWire).IsAssignableFrom(t) && t is { IsInterface: false, IsAbstract: false })
        .ToArray();

    [Fact]
    public void EveryWireType_HasExactlyOneManifest()
    {
        Assert.NotEmpty(WireTypes);
        foreach (var type in WireTypes)
        {
            var manifests = WireManifests.All.Where(e => e.Type == type).Select(e => e.Manifest).ToList();
            Assert.True(manifests.Count == 1,
                $"{type.Name} must have exactly one manifest in WireManifests but has {manifests.Count}: [{string.Join(", ", manifests)}]");
            Assert.True(WireManifests.TryGetManifest(type, out var manifest));
            Assert.Equal(manifests[0], manifest);
        }
    }

    [Fact]
    public void EveryManifest_MapsToOneWireType()
    {
        Assert.Equal(WireManifests.All.Count, WireManifests.All.Select(e => e.Manifest).Distinct().Count());
        foreach (var (manifest, type) in WireManifests.All)
        {
            Assert.True(typeof(IVidarWire).IsAssignableFrom(type), $"{manifest} maps to {type.Name}, which is not IVidarWire");
            Assert.Matches(new Regex(@"^[A-Za-z0-9]+\.v[1-9][0-9]*$"), manifest);
            Assert.True(WireManifests.TryGetType(manifest, out var resolved));
            Assert.Equal(type, resolved);
        }
    }

    [Fact]
    public void EveryMessageClass_IsEitherAWireMessageOrDeclaredHostLocal()
    {
        var unclassified = WireManifests.UnclassifiedMessageTypes();
        Assert.True(unclassified.Count == 0,
            "Mark as IVidarWire (and add a manifest) or list as host-local in WireManifests: " +
            string.Join(", ", unclassified.Select(t => t.Name)));
    }

    [Fact]
    public void PluginsNamespace_HoldsNoUnmarkedMessage()
    {
        // Vidar.Core.Plugins carries the manifest's parts (sent inside RegisterPlugin), the base
        // actor and marker types. Anything else added there must be looked at.
        var known = new[]
        {
            "PluginActorBase", "PluginManifest", "PluginOAuth", "PluginUi", "PluginUiCard", "PluginField",
            "PluginFieldOption", "PluginAction", "PluginRegistry", "PluginStatuses",
        };
        var unknown = typeof(IVidarWire).Assembly.GetTypes()
            .Where(t => t.Namespace == "Vidar.Core.Plugins" && t is { IsClass: true, IsNested: false, IsPublic: true }
                && !typeof(IVidarWire).IsAssignableFrom(t) && !known.Contains(t.Name))
            .Select(t => t.Name).ToList();
        Assert.True(unknown.Count == 0, "Unreviewed types in Vidar.Core.Plugins: " + string.Join(", ", unknown));
    }

    [Fact]
    public void KeyMessages_KeepTheirNames()
    {
        Assert.True(WireManifests.TryGetManifest(typeof(DeviceCommand), out var command));
        Assert.Equal("DeviceCommand.v1", command);
        Assert.True(WireManifests.TryGetType("RegisterPlugin.v1", out var register));
        Assert.Equal(typeof(RegisterPlugin), register);
        Assert.False(WireManifests.TryGetType("DeviceCommand.v9", out _));
    }

    [Fact]
    public void AnnouncedVersion_IsTheProtocolVersion_UnlessTheTestSwitchOverridesIt()
    {
        Assert.Equal(1, WireProtocol.Version);
        Assert.Equal(WireProtocol.Version, WireProtocol.AnnouncedVersion(_ => null));
        Assert.Equal(WireProtocol.Version, WireProtocol.AnnouncedVersion(_ => "not a number"));
        Assert.Equal(2, WireProtocol.AnnouncedVersion(name =>
            name == WireProtocol.TestVersionEnvironmentVariable ? "2" : null));
    }
}
