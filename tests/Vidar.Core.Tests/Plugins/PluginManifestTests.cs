using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Vidar.Core.Plugins;

namespace Vidar.Core.Tests.Plugins;

public sealed class PluginManifestTests
{
    [Fact]
    public void Default_UsesIdAsDisplayName_WithNoFieldsAndNoActions()
    {
        var manifest = PluginManifest.Default("my-plugin");

        Assert.Equal("my-plugin", manifest.DisplayName);
        Assert.Empty(manifest.Settings);
        Assert.Empty(manifest.Actions);
    }

    [Fact]
    public void PasswordField_IsAlwaysSecret()
    {
        Assert.True(new PluginField("mqttPassword", "Password", PluginFieldType.Password).IsSecret);
    }

    [Fact]
    public void TextField_IsSecretOnlyWhenFlagged()
    {
        Assert.False(new PluginField("host", "Host").IsSecret);
        Assert.True(new PluginField("key", "Key", Secret: true).IsSecret);
    }

    // Cluster messages are serialized by Newtonsoft with type names. A collection expression on a
    // List<> property can compile to a compiler-generated type that exists only in the sending
    // assembly, which the host cannot deserialize. Guard the manifest's shape: every type name on
    // the wire must come from Vidar.Core or the BCL.
    [Fact]
    public void Manifest_RoundTripsThroughNewtonsoft_WithOnlyCoreAndSystemTypeNames()
    {
        var manifest = new PluginManifest(
            "Example", "E", "An example",
            new List<PluginField>
            {
                new("host", "Host", Placeholder: "192.168.1.1", DefaultValue: "localhost", Required: true),
                new("password", "Password", PluginFieldType.Password),
            },
            new List<PluginAction>
            {
                new("add-device", "Add device", PluginActionKind.AddDevice,
                    new List<PluginField> { new("host", "Host", Required: true) }, "Adds a device"),
            });

        var settings = new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.All };
        var json = JsonConvert.SerializeObject(manifest, settings);

        var typeNames = Regex.Matches(json, "\"\\$type\":\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();
        Assert.NotEmpty(typeNames);
        Assert.All(typeNames, name =>
            Assert.True(name.StartsWith("Vidar.Core.") || name.StartsWith("System."), $"unexpected wire type: {name}"));
        Assert.DoesNotContain(typeNames, name => name.Contains('<'));

        var back = JsonConvert.DeserializeObject<PluginManifest>(json, settings)!;
        Assert.Equal("Example", back.DisplayName);
        Assert.Equal(2, back.Settings.Count);
        Assert.True(back.Settings[1].IsSecret);
        Assert.Equal(PluginActionKind.AddDevice, back.Actions[0].Kind);
        Assert.Equal("host", back.Actions[0].Inputs[0].Key);
    }
}
