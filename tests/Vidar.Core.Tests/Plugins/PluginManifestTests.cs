using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Vidar.Core.Messages;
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

    // ── Extensions: all optional, so manifests written before them are unchanged ──

    [Fact]
    public void NewMembers_DefaultToAbsent()
    {
        var manifest = new PluginManifest("X", "", "", new List<PluginField>(), new List<PluginAction>());
        Assert.Null(manifest.DeviceSettings);
        Assert.Null(manifest.OAuth);
        Assert.Null(PluginManifest.Default("x").DeviceSettings);
        Assert.Null(PluginManifest.Default("x").OAuth);
        Assert.Null(manifest.Ui);
        Assert.Null(PluginManifest.Default("x").Ui);

        Assert.Null(new PluginField("host", "Host").Options);

        var result = new PluginActionResult(PluginActionOutcome.Ok, "done");
        Assert.Null(result.Details);
        Assert.Null(result.Next);
    }

    // Enum members are appended, never reordered: the numeric value is what crosses the cluster
    // and what is stored with the manifest.
    [Fact]
    public void EnumMembers_KeepTheirValues_NewOnesAreAppended()
    {
        Assert.Equal(0, (int)PluginFieldType.Text);
        Assert.Equal(1, (int)PluginFieldType.Password);
        Assert.Equal(2, (int)PluginFieldType.Number);
        Assert.Equal(3, (int)PluginFieldType.Boolean);
        Assert.Equal(4, (int)PluginFieldType.Select);

        Assert.Equal(0, (int)PluginActionKind.General);
        Assert.Equal(1, (int)PluginActionKind.AddDevice);
        Assert.Equal(2, (int)PluginActionKind.Step);
    }

    [Fact]
    public void SelectField_IsNotSecretByItself()
    {
        Assert.False(new PluginField("region", "Region", PluginFieldType.Select,
            Options: new List<PluginFieldOption> { new("EU", "Europe") }).IsSecret);
    }

    private static readonly JsonSerializerSettings WireSettings = new() { TypeNameHandling = TypeNameHandling.All };

    private static void AssertOnlyCoreAndSystemTypeNames(string json)
    {
        var typeNames = Regex.Matches(json, "\"\\$type\":\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();
        Assert.NotEmpty(typeNames);
        Assert.All(typeNames, name =>
            Assert.True(name.StartsWith("Vidar.Core.") || name.StartsWith("System."), $"unexpected wire type: {name}"));
        Assert.DoesNotContain(typeNames, name => name.Contains('<'));
    }

    [Fact]
    public void ExtendedManifest_RoundTripsThroughNewtonsoft_WithOnlyCoreAndSystemTypeNames()
    {
        var manifest = new PluginManifest(
            "Example", "E", "An example",
            new List<PluginField>(),
            new List<PluginAction>
            {
                new("sign-in", "Sign in", PluginActionKind.General,
                    new List<PluginField>
                    {
                        new("region", "Region", PluginFieldType.Select, DefaultValue: "EU",
                            Options: new List<PluginFieldOption> { new("EU", "Europe"), new("US", "United States") }),
                        new("email", "Email", Required: true),
                    }),
                new("verify", "Verify", PluginActionKind.Step,
                    new List<PluginField> { new("code", "Code", Required: true) }),
            },
            DeviceSettings: new List<PluginField> { new("host", "Host / IP") },
            OAuth: new PluginOAuth("https://example.test/authorize", "a b"));

        var json = JsonConvert.SerializeObject(manifest, WireSettings);
        AssertOnlyCoreAndSystemTypeNames(json);

        var back = JsonConvert.DeserializeObject<PluginManifest>(json, WireSettings)!;
        var region = back.Actions[0].Inputs[0];
        Assert.Equal(PluginFieldType.Select, region.Type);
        Assert.Equal(new[] { new PluginFieldOption("EU", "Europe"), new PluginFieldOption("US", "United States") }, region.Options);
        Assert.Equal(PluginActionKind.Step, back.Actions[1].Kind);
        Assert.Equal("host", Assert.Single(back.DeviceSettings!).Key);
        Assert.Equal(new PluginOAuth("https://example.test/authorize", "a b"), back.OAuth);
    }

    [Fact]
    public void ActionResultWithDetailsAndNext_RoundTripsThroughNewtonsoft_WithOnlyCoreAndSystemTypeNames()
    {
        var result = new PluginActionResult(PluginActionOutcome.Ok, "Code sent",
            new List<string> { "one", "two" },
            new PluginActionNext("verify", new Dictionary<string, string> { ["email"] = "a@b.c", ["challengeId"] = "c1" }));

        var json = JsonConvert.SerializeObject(result, WireSettings);
        AssertOnlyCoreAndSystemTypeNames(json);

        var back = JsonConvert.DeserializeObject<PluginActionResult>(json, WireSettings)!;
        Assert.Equal(new[] { "one", "two" }, back.Details);
        Assert.Equal("verify", back.Next!.ActionId);
        Assert.Equal("c1", back.Next.Values["challengeId"]);
    }

    [Fact]
    public void UpdatePluginSettings_RoundTripsThroughNewtonsoft_WithOnlyCoreAndSystemTypeNames()
    {
        var msg = new UpdatePluginSettings("dreo",
            new Dictionary<string, string> { ["account.token"] = "tok" },
            new List<string> { "stale" }, Enabled: true);

        var json = JsonConvert.SerializeObject(msg, WireSettings);
        AssertOnlyCoreAndSystemTypeNames(json);

        var back = JsonConvert.DeserializeObject<UpdatePluginSettings>(json, WireSettings)!;
        Assert.Equal("dreo", back.PluginId);
        Assert.Equal("tok", back.Set["account.token"]);
        Assert.Equal(new[] { "stale" }, back.Remove);
        Assert.True(back.Enabled);
    }

    // ── UI section ───────────────────────────────────────────────────────

    [Fact]
    public void UiCard_DefaultsToAllDevices_CoveringEverything()
    {
        var card = new PluginUiCard("card.js");
        Assert.Null(card.DeviceClass);
        Assert.Null(card.CapabilityTypes);
        Assert.True(card.CoversAll);
        Assert.Null(card.Covers);
        Assert.Null(card.Version);
    }

    [Fact]
    public void ManifestWithUi_RoundTripsThroughNewtonsoft_WithOnlyCoreAndSystemTypeNames()
    {
        var manifest = new PluginManifest(
            "Example", "E", "An example", new List<PluginField>(), new List<PluginAction>(),
            Ui: new PluginUi(new List<PluginUiCard>
            {
                new("card.js", DeviceClass: "tv", Version: "0123456789abcdef"),
                new("extra.js", CapabilityTypes: new List<string> { "media.playback", "media.volume" },
                    CoversAll: false, Covers: new List<string> { "media.playback" }),
            }));

        var json = JsonConvert.SerializeObject(manifest, WireSettings);
        AssertOnlyCoreAndSystemTypeNames(json);

        var back = JsonConvert.DeserializeObject<PluginManifest>(json, WireSettings)!;
        Assert.Equal(2, back.Ui!.Cards.Count);
        Assert.Equal("card.js", back.Ui.Cards[0].Asset);
        Assert.Equal("tv", back.Ui.Cards[0].DeviceClass);
        Assert.Equal("0123456789abcdef", back.Ui.Cards[0].Version);
        Assert.True(back.Ui.Cards[0].CoversAll);
        Assert.Equal(new[] { "media.playback", "media.volume" }, back.Ui.Cards[1].CapabilityTypes);
        Assert.False(back.Ui.Cards[1].CoversAll);
        Assert.Equal(new[] { "media.playback" }, back.Ui.Cards[1].Covers);
    }

    [Fact]
    public void UiAssetMessages_RoundTripThroughNewtonsoft_WithOnlyCoreAndSystemTypeNames()
    {
        var chunk = new UiAssetChunk("card.js", new byte[] { 1, 2, 3 }, 3, "0123456789abcdef", true);

        var json = JsonConvert.SerializeObject(chunk, WireSettings);
        AssertOnlyCoreAndSystemTypeNames(json);
        var back = JsonConvert.DeserializeObject<UiAssetChunk>(json, WireSettings)!;
        Assert.Equal(new byte[] { 1, 2, 3 }, back.Data);
        Assert.Equal(3, back.TotalLength);
        Assert.True(back.Found);

        var request = JsonConvert.DeserializeObject<GetUiAsset>(
            JsonConvert.SerializeObject(new GetUiAsset("card.js", 49152), WireSettings), WireSettings)!;
        Assert.Equal(new GetUiAsset("card.js", 49152), request);
    }
}
